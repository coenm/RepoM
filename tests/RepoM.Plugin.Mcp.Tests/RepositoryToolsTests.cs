namespace RepoM.Plugin.Mcp.Tests;

using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Store;
using RepoM.Plugin.Mcp.Tools;
using Xunit;

public class RepositoryToolsTests
{
    private readonly IRepositoryStore _repositoryStore;

    public RepositoryToolsTests()
    {
        _repositoryStore = A.Fake<IRepositoryStore>();
    }

    [Fact]
    public void ListRepositories_ShouldReturnAllRepositories_WhenNoFilterIsSpecified()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        // act
        var result = RepositoryTools.ListRepositories(_repositoryStore);

        // assert
        result.Should().HaveCount(2);
    }

    [Fact]
    public void ListRepositories_ShouldFilterByName_WhenNameFilterIsSpecified()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        // act
        var result = RepositoryTools.ListRepositories(_repositoryStore, nameFilter: "RepoA");

        // assert
        result.Should().ContainSingle().Which.Name.Should().Be("RepoA");
    }

    [Fact]
    public void ListRepositories_ShouldReturnEmpty_WhenNoRepositoriesMatchFilter()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        // act
        var result = RepositoryTools.ListRepositories(_repositoryStore, nameFilter: "NonExistent");

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public void FindRepositories_ShouldFilterByBranch()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        // act
        var result = RepositoryTools.FindRepositories(_repositoryStore, branch: "main");

        // assert
        result.Should().ContainSingle().Which.Name.Should().Be("RepoA");
    }

    [Fact]
    public void FindRepositories_ShouldFilterByName()
    {
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        var result = RepositoryTools.FindRepositories(_repositoryStore, nameFilter: "repoa");

        result.Should().ContainSingle().Which.Name.Should().Be("RepoA");
    }

    [Fact]
    public void FindRepositories_ShouldFilterByHasLocalChanges()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());

        // act
        var result = RepositoryTools.FindRepositories(_repositoryStore, hasLocalChanges: true);

        // assert
        result.Should().ContainSingle().Which.Name.Should().Be("RepoB");
    }

    [Fact]
    public void FindRepositories_ShouldCombineStatusAndRemoteFilters()
    {
        var repositories = CreateSampleRepositories().ToList();
        repositories[1].BehindBy = 2;
        A.CallTo(() => _repositoryStore.Items).Returns(repositories);

        var matches = RepositoryTools.FindRepositories(_repositoryStore,
            isBehind: true, hasUnpushedChanges: true, remoteUrl: "USER/repob");
        var clean = RepositoryTools.FindRepositories(_repositoryStore,
            isBehind: false, hasUnpushedChanges: false, remoteUrl: "RepoA");
        var missing = RepositoryTools.FindRepositories(_repositoryStore, remoteUrl: "nonexistent");

        matches.Should().ContainSingle().Which.Name.Should().Be("RepoB");
        clean.Should().ContainSingle().Which.Name.Should().Be("RepoA");
        missing.Should().BeEmpty();
    }

    [Fact]
    public void GetRepository_ShouldUseNormalizedPathAndReturnRepositoryDetails()
    {
        var repository = CreateSampleRepositories().First();
        repository.Branches = ["main", "feature"];
        repository.Tags = ["v1"];
        repository.AheadBy = 2;
        A.CallTo(() => _repositoryStore.Lookup("c:/repos/repoa"))
            .Returns(DynamicData.Kernel.Optional.Some(repository));

        var result = RepositoryTools.GetRepository(_repositoryStore, @"C:\repos\RepoA\");

        result.Should().NotBeNull();
        result.Name.Should().Be("RepoA");
        result.Branches.Should().Equal("main", "feature");
        result.Tags.Should().Equal("v1");
        result.AheadBy.Should().Be(2);
        result.HasUnpushedChanges.Should().BeTrue();
        result.Remotes.Should().ContainSingle().Which.Url.Should().Be("https://github.com/user/RepoA.git");
    }

    [Fact]
    public void GetRepository_ShouldReturnNull_WhenRepositoryNotFound()
    {
        // arrange
        A.CallTo(() => _repositoryStore.Items).Returns(CreateSampleRepositories());
        A.CallTo(() => _repositoryStore.Lookup(A<string>._)).Returns(DynamicData.Kernel.Optional<RepositoryInfo>.None);

        // act
        var result = RepositoryTools.GetRepository(_repositoryStore, "c:/nonexistent");

        // assert
        result.Should().BeNull();
    }

    [Fact]
    public void GetRepository_ShouldReturnRepository_WhenPathMatches()
    {
        // arrange
        var repos = CreateSampleRepositories().ToList();
        A.CallTo(() => _repositoryStore.Items).Returns(repos);
        A.CallTo(() => _repositoryStore.Lookup(A<string>._)).Returns(DynamicData.Kernel.Optional<RepositoryInfo>.None);

        // act
        var result = RepositoryTools.GetRepository(_repositoryStore, "C:/repos/RepoA");

        // assert
        result.Should().NotBeNull();
        result!.Name.Should().Be("RepoA");
    }

    private static IEnumerable<RepositoryInfo> CreateSampleRepositories()
    {
        yield return new RepositoryInfo
        {
            Name = "RepoA",
            Path = "C:/repos/RepoA",
            SafePath = "c:/repos/repoa",
            CurrentBranch = "main",
            Remotes = [new Remote("origin", "https://github.com/user/RepoA.git"),],
        };

        yield return new RepositoryInfo
        {
            Name = "RepoB",
            Path = "C:/repos/RepoB",
            SafePath = "c:/repos/repob",
            CurrentBranch = "feature/new-feature",
            LocalModified = 3,
            Remotes = [new Remote("origin", "https://github.com/user/RepoB.git"),],
        };
    }
}
