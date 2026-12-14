namespace RepoM.Plugin.AzureDevOps.Tests.Internal;

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using FakeItEasy;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.TeamFoundation.SourceControl.WebApi;
using Microsoft.VisualStudio.Services.Common;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryFiltering.Clause.Terms;
using RepoM.Plugin.AzureDevOps.Internal;
using RepoM.Plugin.AzureDevOps.RepositoryFiltering;
using Xunit;

public class AzureDevOpsPullRequestServiceTests
{
    private readonly IAzureDevopsConfiguration _configuration = A.Fake<IAzureDevopsConfiguration>();
    private readonly ILogger _logger = A.Fake<ILogger>();

    [Fact]
    public async Task Refreshes_ShouldSkipOverlapsIndependentlyAndRunAgainAfterCompletion()
    {
        const string PROJECT = "project";
        A.CallTo(() => _configuration.DefaultProjectId).Returns(PROJECT);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        using var client = A.Fake<GitHttpClient>(o => o.WithArgumentsForConstructor(() =>
            new GitHttpClient(new Uri("https://dev.azure.com/org/"), new VssCredentials())));
        var repositories = new TaskCompletionSource<List<GitRepository>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pullRequests = new TaskCompletionSource<List<GitPullRequest>>(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).Returns(repositories.Task);
        A.CallTo(() => client.GetPullRequestsByProjectAsync(PROJECT,
            A<GitPullRequestSearchCriteria>._, null, null, null, null, default)).Returns(pullRequests.Task);

        Task firstRepositories = sut.UpdateProjectsAsync(client);
        Task firstPrs = sut.RefreshAsync(client);
        await sut.RefreshAsync(client).WaitAsync(TimeSpan.FromSeconds(5));
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).MustHaveHappenedOnceExactly();
        A.CallTo(() => client.GetPullRequestsByProjectAsync(PROJECT,
            A<GitPullRequestSearchCriteria>._, null, null, null, null, default)).MustHaveHappenedOnceExactly();

        repositories.SetResult([]);
        pullRequests.SetResult([]);
        await Task.WhenAll(firstRepositories, firstPrs);
        await Task.WhenAll(sut.UpdateProjectsAsync(client), sut.UpdatePullRequests(client));
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).MustHaveHappenedTwiceExactly();
        A.CallTo(() => client.GetPullRequestsByProjectAsync(PROJECT,
            A<GitPullRequestSearchCriteria>._, null, null, null, null, default)).MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task Refresh_ShouldBeAvailableAgainAfterClientFailure()
    {
        const string PROJECT = "project";
        A.CallTo(() => _configuration.DefaultProjectId).Returns(PROJECT);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        using var client = A.Fake<GitHttpClient>(o => o.WithArgumentsForConstructor(() =>
            new GitHttpClient(new Uri("https://dev.azure.com/org/"), new VssCredentials())));
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default))
            .ReturnsNextFromSequence(Task.FromException<List<GitRepository>>(new InvalidOperationException()), Task.FromResult(new List<GitRepository>()));

        await sut.UpdateProjectsAsync(client);
        await sut.UpdateProjectsAsync(client);

        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).MustHaveHappenedTwiceExactly();
    }

    [Fact]
    public async Task ProjectRegistrationRefresh_ShouldWaitForRunningRefresh()
    {
        const string PROJECT = "project";
        A.CallTo(() => _configuration.DefaultProjectId).Returns(PROJECT);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        using var client = A.Fake<GitHttpClient>(o => o.WithArgumentsForConstructor(() =>
            new GitHttpClient(new Uri("https://dev.azure.com/org/"), new VssCredentials())));
        var firstResponse = new TaskCompletionSource<List<GitRepository>>(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default))
            .ReturnsNextFromSequence(firstResponse.Task, Task.FromResult(new List<GitRepository>()));

        Task first = sut.UpdateProjectsAsync(client);
        Task registration = sut.UpdateProjectsAsync(client, waitForCurrent: true);
        registration.IsCompleted.Should().BeFalse();
        firstResponse.SetResult([]);
        await Task.WhenAll(first, registration);

        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).MustHaveHappenedTwiceExactly();
    }

    [Theory]
    [InlineData("pr", "https://user@dev.azure.com/org/my%20project/_git/repo/")]
    [InlineData("prs", "git@ssh.dev.azure.com:v3/org/my project/repo")]
    public async Task Filter_ShouldMatchOnlyRepositoryWithOpenPr_AfterDefaultProjectRefresh(string filter, string origin)
    {
        const string PROJECT = "my project";
        A.CallTo(() => _configuration.DefaultProjectId).Returns(PROJECT);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        using var client = A.Fake<GitHttpClient>(o => o.WithArgumentsForConstructor(() =>
            new GitHttpClient(new Uri("https://dev.azure.com/org/"), new VssCredentials())));
        var repo = new GitRepository
            {
                Id = Guid.NewGuid(),
                RemoteUrl = "https://dev.azure.com/org/my%20project/_git/repo",
                SshUrl = "git@ssh.dev.azure.com:v3/org/my project/repo",
            };
        var other = new GitRepository { Id = Guid.NewGuid(), RemoteUrl = repo.RemoteUrl + "2", };
        A.CallTo(() => client.GetRepositoriesAsync(PROJECT, true, true, true, null, default)).Returns(new List<GitRepository> { repo, other, });
        A.CallTo(() => client.GetPullRequestsByProjectAsync(PROJECT,
            A<GitPullRequestSearchCriteria>.That.Matches(c => c.Status == PullRequestStatus.Active), null, null, null, null, default))
            .Returns(new List<GitPullRequest> { new() { Repository = repo, PullRequestId = 42, Title = "Open", }, });

        await sut.UpdatePullRequests(client);
        await sut.UpdateProjectsAsync(client);

        var matcher = new HasPullRequestsMatcher(sut, _logger, true);
        var term = new SimpleTerm("has", filter);
        matcher.IsMatch(LocalRepository("clone", origin), term).Should().BeTrue();
        matcher.IsMatch(LocalRepository("other", other.RemoteUrl), term).Should().BeFalse();

        static IRepository LocalRepository(string path, string url)
        {
            var repository = A.Fake<IRepository>();
            A.CallTo(() => repository.SafePath).Returns(path);
            A.CallTo(() => repository.Remotes).Returns([new Remote("origin", url)]);
            return repository;
        }
    }

    [Fact]
    public void Ctor_ShouldThrow_WhenArgumentNull()
    {
        // arrange

        // act
        Func<AzureDevOpsPullRequestService> act1 = () => new AzureDevOpsPullRequestService(A.Dummy<IAzureDevopsConfiguration>(), null!);
        Func<AzureDevOpsPullRequestService> act2 = () => new AzureDevOpsPullRequestService(null!, A.Dummy<ILogger>());

        // assert
        act1.Should().Throw<ArgumentNullException>();
        act2.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Ctor_ShouldNotThrow_WhenPatIsNullOrEmpty()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);

        // act
        Action act = () =>
        {
            using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        };

        // assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task InitializeAsync_ShouldReturnCompletedTask_WhenConnectionIsNull()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        // act
        Func<Task> act = async () => await sut.InitializeAsync();

        // assert
        await act.Should().NotThrowAsync();
    }

    [Fact]
    public void GetPullRequests_ShouldReturnEmptyList_WhenNotInitialized()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result = sut.GetPullRequests(repository, "myProject", null);

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void GetPullRequests_ShouldReturnEmptyList_WhenRepoIdIsProvidedButNotInitialized()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result = sut.GetPullRequests(repository, "myProject", Guid.NewGuid().ToString());

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void CountPullRequests_ShouldReturnZero_WhenNoRepositoriesKnown()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        var result = sut.CountPullRequests(repository);

        // assert
        result.Should().Be(0);
    }

    [Fact]
    public void Dispose_ShouldNotThrow_WhenNotInitialized()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        // act
        Action act = () => sut.Dispose();

        // assert
        act.Should().NotThrow();
    }

    [Fact]
    public void Dispose_ShouldNotThrow_WhenCalledMultipleTimes()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        // act
        Action act = () =>
        {
            sut.Dispose();
            sut.Dispose();
        };

        // assert
        act.Should().NotThrow();
    }

    [Fact]
    public async Task InitializeAsync_ShouldReturnCompletedTask_WhenPatIsEmpty()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(string.Empty);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        // act
        await sut.InitializeAsync();

        // assert - should log warning because no connection was established
        A.CallTo(_logger)
            .Where(call => call.Method.Name == "Log" && call.Arguments.Get<LogLevel>(0) == LogLevel.Warning)
            .MustHaveHappened();
    }

    [Fact]
    public void GetPullRequests_ShouldReturnEmptyList_WhenRepoIdIsInvalidGuid()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result = sut.GetPullRequests(repository, "myProject", "not-a-valid-guid");

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void GetPullRequests_ShouldReturnEmptyList_WhenRepoIdIsEmptyGuid()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result = sut.GetPullRequests(repository, "myProject", Guid.Empty.ToString());

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void Ctor_ShouldNotThrow_WhenPatIsProvided_ButBaseUrlIsNull()
    {
        // arrange - PAT given but URL is null; VssConnection will throw, ctor should catch it
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns("some-pat");
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);

        // act
        Action act = () =>
        {
            using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);
        };

        // assert - constructor catches the exception internally
        act.Should().NotThrow();
    }

    [Fact]
    public async Task InitializeAsync_ShouldLogWarning_WhenConnectionIsNull()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        // act
        await sut.InitializeAsync();

        // assert
        A.CallTo(_logger)
            .Where(call => call.Method.Name == "Log" && call.Arguments.Get<LogLevel>(0) == LogLevel.Warning)
            .MustHaveHappened();
    }

    [Fact]
    public void CountPullRequests_ShouldReturnZero_WhenRepositoryHasNoRemotes()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        var result = sut.CountPullRequests(repository);

        // assert
        result.Should().Be(0);
    }

    [Fact]
    public void CountPullRequests_ShouldReturnZero_WhenRepositoryHasNonOriginRemote()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>
        {
            new("upstream", "https://dev.azure.com/org/project/_git/repo"),
        });

        // act
        var result = sut.CountPullRequests(repository);

        // assert
        result.Should().Be(0);
    }

    [Fact]
    public void CountPullRequests_ShouldReturnZero_WhenRepositoryHasOriginRemote_ButNoDevOpsRepos()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>
        {
            new("Origin", "https://dev.azure.com/org/project/_git/repo"),
        });

        // act
        var result = sut.CountPullRequests(repository);

        // assert
        result.Should().Be(0);
    }

    [Fact]
    public void GetPullRequests_ShouldReturnSameEmptyList_WhenCalledMultipleTimes()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result1 = sut.GetPullRequests(repository, "myProject", null);
        IReadOnlyList<PullRequest> result2 = sut.GetPullRequests(repository, "myProject", null);

        // assert - should return same cached empty list instance
        result1.Should().BeEmpty();
        result2.Should().BeEmpty();
        result1.Should().BeSameAs(result2);
    }

    [Fact]
    public void GetPullRequests_ShouldReturnEmptyList_WhenProjectIdIsWhitespace()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act
        IReadOnlyList<PullRequest> result = sut.GetPullRequests(repository, "  ", null);

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void CountPullRequests_ShouldCacheMapping_WhenCalledMultipleTimesForSameRepo()
    {
        // arrange
        A.CallTo(() => _configuration.AzureDevOpsPersonalAccessToken).Returns(null);
        A.CallTo(() => _configuration.AzureDevOpsBaseUrl).Returns(null);
        using var sut = new AzureDevOpsPullRequestService(_configuration, _logger);

        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.SafePath).Returns("C:/some/path");
        A.CallTo(() => repository.Remotes).Returns(new List<Remote>());

        // act - call twice to exercise the caching path
        var result1 = sut.CountPullRequests(repository);
        var result2 = sut.CountPullRequests(repository);

        // assert
        result1.Should().Be(0);
        result2.Should().Be(0);
    }
}
