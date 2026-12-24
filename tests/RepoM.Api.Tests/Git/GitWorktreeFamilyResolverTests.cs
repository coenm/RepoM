namespace RepoM.Api.Tests.Git;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.Common;
using RepoM.Api.Git;
using RepoM.Api.Git.ProcessExecution;
using RepoM.Api.IO.ModuleBasedRepositoryActionProvider;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Repositories;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Persistence;
using RepoM.Core.Repositories.Scanning;
using RepoM.Core.Repositories.Store;
using RepoM.Core.Repositories.Watching;
using Xunit;
using GitCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

public sealed class GitWorktreeFamilyResolverTests
{
    private const string PRIMARY = @"C:\repos\main.git";
    private const string FEATURE = @"C:\repos\feature";
    private const string IGNORED = @"C:\repos\ignored";
    private const string OUTSIDE = @"C:\outside\other";
    private const string MISSING = @"C:\repos\missing";
    private const string WORKTREES =
        "worktree C:/repos/main.git\0bare\0\0"
        + "worktree C:/repos/feature\0HEAD abc\0branch refs/heads/feature\0\0"
        + "worktree C:/repos/ignored\0HEAD abc\0detached\0\0"
        + "worktree C:/outside/other\0HEAD abc\0detached\0\0"
        + "worktree C:/repos/missing\0HEAD abc\0detached\0prunable missing\0\0";

    private readonly MockFileSystem _fileSystem = new();
    private readonly IGitCommander _commander = A.Fake<IGitCommander>();
    private readonly IRepositoryIgnoreStore _ignoreStore = A.Fake<IRepositoryIgnoreStore>();
    private readonly GitWorktreeFamilyResolver _sut;

    public GitWorktreeFamilyResolverTests()
    {
        _fileSystem.AddDirectory(PRIMARY);
        _fileSystem.AddDirectory(FEATURE);
        _fileSystem.AddDirectory(IGNORED);
        _fileSystem.AddDirectory(OUTSIDE);
        A.CallTo(() => _commander.CommandAsync(A<string>._, A<CancellationToken>._, A<string[]>._)).Returns(WORKTREES);
        A.CallTo(() => _commander.CommandInGitDirectoryAsync(A<string>._, A<CancellationToken>._, A<string[]>._)).Returns(WORKTREES);
        A.CallTo(() => _ignoreStore.IsIgnored(IGNORED)).Returns(true);
        _sut = new GitWorktreeFamilyResolver(new GitWorktreeReader(_commander), _fileSystem, _ignoreStore);
    }

    [Fact]
    public async Task ResolveAsync_ShouldGroupScannedWorktreeWithRealBarePrimary()
    {
        var directory = Directory.CreateTempSubdirectory("RepoM-worktree-family-tests-");
        try
        {
            var scanRoot = Directory.CreateDirectory(Path.Combine(directory.FullName, "repos")).FullName;
            var seedPath = Path.Combine(directory.FullName, "seed");
            var primaryPath = Path.Combine(scanRoot, "primary.git");
            var worktreePath = Path.Combine(scanRoot, "feature");
            LibGit2Sharp.Repository.Init(seedPath);
            using (var repository = new LibGit2Sharp.Repository(seedPath))
            {
                repository.Config.Set("core.hooksPath", Path.Combine(directory.FullName, "no-hooks"));
                repository.Config.Set("core.fsmonitor", "false");
                var signature = new LibGit2Sharp.Signature("RepoM test", "test@example.invalid", DateTimeOffset.UtcNow);
                repository.Commit("initial", signature, signature, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
            }

            var fileSystem = new FileSystem();
            var settings = A.Fake<IAppSettingsService>();
            A.CallTo(() => settings.GitExecutablePath).Returns(string.Empty);
            var commander = new ProcessExecutingGitCommander(NullLogger.Instance, settings, fileSystem);
            var cancellationToken = TestContext.Current.CancellationToken;
            await commander.CommandAsync(directory.FullName, cancellationToken, "clone", "--bare", seedPath, primaryPath);
            using (var repository = new LibGit2Sharp.Repository(primaryPath))
            {
                repository.Config.Set("core.hooksPath", Path.Combine(directory.FullName, "no-hooks"));
                repository.Config.Set("core.fsmonitor", "false");
            }

            await commander.CommandInGitDirectoryAsync(primaryPath, cancellationToken, "worktree", "add", "-b", "feature", worktreePath);
            var submodulePath = Path.Combine(seedPath, ".framework");
            await commander.CommandAsync(seedPath, cancellationToken,
                "-c", "protocol.file.allow=always", "submodule", "add", "--", primaryPath, ".framework");
            using var scanner = new GitRepositoryScanner(fileSystem, NullLogger.Instance, new GitRepositoryScannerSettings(1, includeWorktreeCandidates: true));
            var candidates = await scanner.Scan([scanRoot], cancellationToken).ToList();
            var resolver = new GitWorktreeFamilyResolver(new GitWorktreeReader(commander), fileSystem, _ignoreStore);
            var tags = A.Fake<IRepositoryTagsFactory>();
            A.CallTo(() => tags.GetTagsAsync(A<IRepository>._)).Returns(Task.FromResult<IEnumerable<string>>([]));
            var reader = new LibGit2SharpRepositoryInfoReader(tags, commander, NullLogger.Instance);
            var primaryInfo = await reader.ReadAsync(primaryPath, cancellationToken);
            var worktreeInfo = await reader.ReadAsync(worktreePath, cancellationToken);

            primaryInfo.Should().NotBeNull();
            worktreeInfo.Should().NotBeNull();

            var families = await resolver.ResolveAsync(
                [new GitRepositoryCandidate(primaryInfo.Path, primaryInfo.IsBare),
                 new GitRepositoryCandidate(worktreeInfo.Path, worktreeInfo.IsBare),], cancellationToken);

            candidates.Should().BeEquivalentTo(primaryPath, worktreePath);
            families.Should().ContainSingle();
            families[0].PrimaryPath.Should().Be(primaryPath);
            families[0].WorktreePaths.Should().Equal(worktreePath);

            var state = new RepositoryMonitoringStateService();
            var store = new RepositoryStore();
            using var monitor = new RepositoryMonitorService(
                scanner, A.Fake<IRepositoryWatcher>(), reader, store, fileSystem, () => [scanRoot, seedPath],
                state, state, A.Fake<IRepositorySnapshotStore>(),
                new RepositoryMonitorServiceConfiguration(TimeSpan.Zero, true, new RepositoryFamilyResolver(commander, fileSystem, _ignoreStore)),
                NullLogger.Instance);

            await monitor.ScanAsync(cancellationToken);

            store.Items.Should().HaveCount(4);
            store.Items.Should().Contain(item => item.SafePath == primaryPath.Replace('\\', '/') && item.WorktreePaths.Length == 1);
            store.Items.Should().Contain(item => item.SafePath == worktreePath.Replace('\\', '/') && item.WorktreePrimaryPath == primaryPath);
            store.Items.Should().Contain(item => item.SafePath == submodulePath.Replace('\\', '/')
                && item.WorktreePrimaryPath == null && item.WorktreePaths.Length == 0);
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes &= ~FileAttributes.ReadOnly;
            }

            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ResolveAsync_ShouldKeepOnlyDiscoveredExistingNonIgnoredMembers()
    {
        var result = await _sut.ResolveAsync(
            [Candidate(PRIMARY), Candidate(FEATURE), Candidate(IGNORED), Candidate(MISSING),], TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].PrimaryPath.Should().Be(PRIMARY);
        result[0].WorktreePaths.Should().Equal(FEATURE);
        Fake.GetCalls(_commander).Should().ContainSingle();
    }

    [Fact]
    public void IsEligible_ShouldRespectRootBoundariesAndIgnores()
    {
        var resolver = new RepositoryFamilyResolver(_commander, _fileSystem, _ignoreStore);
        _fileSystem.AddDirectory(@"C:\repos-other\feature");

        resolver.IsEligible(FEATURE, [@"C:\repos",]).Should().BeTrue();
        resolver.IsEligible(IGNORED, [@"C:\repos",]).Should().BeFalse();
        resolver.IsEligible(OUTSIDE, [@"C:\repos",]).Should().BeFalse();
        resolver.IsEligible(@"C:\repos-other\feature", [@"C:\repos",]).Should().BeFalse();
    }

    [Fact]
    public async Task ResolveAsync_ShouldExcludeWorktreesWhenPrimaryWasNotDiscovered()
    {
        var result = await _sut.ResolveAsync([Candidate(FEATURE),], TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ShouldExcludeWorktreesWhenPrimaryIsIgnored()
    {
        A.CallTo(() => _ignoreStore.IsIgnored(PRIMARY)).Returns(true);

        var result = await _sut.ResolveAsync([Candidate(PRIMARY), Candidate(FEATURE),], TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ShouldExcludePrunableWorktreeEvenWhenDirectoryExists()
    {
        _fileSystem.AddDirectory(MISSING);

        var result = await _sut.ResolveAsync(
            [Candidate(PRIMARY), Candidate(FEATURE), Candidate(MISSING),], TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].WorktreePaths.Should().Equal(FEATURE);
    }

    [Fact]
    public async Task ResolveAsync_ShouldRejectOutputNotContainingRequestedRepository()
    {
        A.CallTo(() => _commander.CommandAsync(A<string>._, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/elsewhere\0bare\0\0");

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(FEATURE),], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<GitCommandException>();
    }

    [Fact]
    public async Task ResolveAsync_ShouldUseCheckoutPathForSeparateGitDirectory()
    {
        const string GIT_DIRECTORY = "C:/repos/main/.git/modules/.framework";
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._, A<string[]>._))
            .Returns($"worktree {GIT_DIRECTORY}\0HEAD abc\0branch refs/heads/main\0\0");
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._,
                A<string[]>.That.IsSameSequenceAs("rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel")))
            .Returns($"{GIT_DIRECTORY}\r\n{FEATURE}\r\n");

        var result = await _sut.ResolveAsync([Candidate(FEATURE)], TestContext.Current.CancellationToken);

        result.Should().ContainSingle();
        result[0].PrimaryPath.Should().Be(FEATURE);
        result[0].WorktreePaths.Should().BeEmpty();
    }

    [Theory]
    [InlineData("C:/elsewhere", FEATURE)]
    [InlineData("C:/repos/main/.git/modules/.framework", "C:/elsewhere")]
    public async Task ResolveAsync_ShouldRejectSeparateGitDirectoryWithMismatchedRepositoryPaths(string commonDirectory, string checkout)
    {
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/repos/main/.git/modules/.framework\0HEAD abc\0branch refs/heads/main\0\0");
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._,
                A<string[]>.That.IsSameSequenceAs("rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel")))
            .Returns($"{commonDirectory}\n{checkout}\n");

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(FEATURE),], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<GitCommandException>();
    }

    [Theory]
    [InlineData("")]
    [InlineData("C:/repos/main/.git/modules/.framework\n")]
    [InlineData("C:/repos/main/.git/modules/.framework\nC:/repos/feature\nC:/extra\n")]
    public async Task ResolveAsync_ShouldRejectSeparateGitDirectoryWithInvalidPathCount(string repositoryPaths)
    {
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/repos/main/.git/modules/.framework\0HEAD abc\0branch refs/heads/main\0\0");
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._,
                A<string[]>.That.IsSameSequenceAs("rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel")))
            .Returns(repositoryPaths);

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(FEATURE),], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<GitCommandException>()
            .WithMessage($"Git worktree list does not contain the requested repository '{FEATURE}'.");
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task ResolveAsync_ShouldNotReadSeparatePathsForBareRepositories(bool candidateIsBare, bool primaryIsBare)
    {
        var output = $"worktree C:/elsewhere\0{(primaryIsBare ? "bare\0" : "HEAD abc\0detached\0")}\0";
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._, A<string[]>._)).Returns(output);
        A.CallTo(() => _commander.CommandInGitDirectoryAsync(FEATURE, A<CancellationToken>._, A<string[]>._)).Returns(output);

        Func<Task> resolve = () => _sut.ResolveAsync(
            [new GitRepositoryCandidate(FEATURE, candidateIsBare)], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<GitCommandException>()
            .WithMessage($"Git worktree list does not contain the requested repository '{FEATURE}'.");
        A.CallTo(() => _commander.CommandAsync(FEATURE, A<CancellationToken>._,
                A<string[]>.That.IsSameSequenceAs("rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel")))
            .MustNotHaveHappened();
    }

    [Fact]
    public async Task ResolveAsync_ShouldSkipPrunablePrimaryEvenIfDiscovered()
    {
        A.CallTo(() => _commander.CommandInGitDirectoryAsync(PRIMARY, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/repos/main.git\0bare\0prunable missing\0\0"
                + "worktree C:/repos/feature\0HEAD abc\0detached\0\0");

        var result = await _sut.ResolveAsync(
            [Candidate(PRIMARY), Candidate(FEATURE)], TestContext.Current.CancellationToken);

        result.Should().BeEmpty();
        Fake.GetCalls(_commander).Should().ContainSingle();
    }

    [Fact]
    public async Task ResolveAsync_ShouldCancelBeforeReadingCandidates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(PRIMARY),], cts.Token);

        await resolve.Should().ThrowAsync<OperationCanceledException>();
        Fake.GetCalls(_commander).Should().BeEmpty();
    }

    [Fact]
    public async Task ResolveAsync_ShouldRejectDuplicatePathsInGitOutput()
    {
        A.CallTo(() => _commander.CommandAsync(A<string>._, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/repos/feature\0HEAD abc\0detached\0\0"
                + "worktree C:/repos/feature\0HEAD abc\0detached\0\0");

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(FEATURE),], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<GitCommandException>();
    }

    [Fact]
    public async Task ResolveAsync_ShouldPropagateGitFailures()
    {
        A.CallTo(() => _commander.CommandAsync(A<string>._, A<CancellationToken>._, A<string[]>._))
            .ThrowsAsync(new IOException("Git failed"));
        A.CallTo(() => _commander.CommandInGitDirectoryAsync(A<string>._, A<CancellationToken>._, A<string[]>._))
            .ThrowsAsync(new IOException("Git failed"));

        Func<Task> resolve = () => _sut.ResolveAsync([Candidate(PRIMARY), Candidate(FEATURE)], TestContext.Current.CancellationToken);

        await resolve.Should().ThrowAsync<IOException>().WithMessage("Git failed");
    }

    private static GitRepositoryCandidate Candidate(string path) => new(path, path == PRIMARY);
}
