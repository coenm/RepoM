namespace RepoM.Api.Tests.Git;

using System;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.Common;
using RepoM.Api.Git;
using RepoM.Api.Git.ProcessExecution;
using Xunit;
using GitCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

public sealed class GitWorktreeReaderTests
{
    [Fact]
    public async Task ReadAsync_ShouldDiscoverActualLinkedWorktreeFromEitherCheckout()
    {
        var directory = Directory.CreateTempSubdirectory("RepoM-worktree-tests-");
        try
        {
            var primaryPath = Path.Combine(directory.FullName, "primary");
            var worktreePath = Path.Combine(directory.FullName, "feature space");
            LibGit2Sharp.Repository.Init(primaryPath);
            using (var repository = new LibGit2Sharp.Repository(primaryPath))
            {
                repository.Config.Set("core.hooksPath", Path.Combine(directory.FullName, "no-hooks"));
                repository.Config.Set("core.fsmonitor", "false");
                var signature = new LibGit2Sharp.Signature("RepoM test", "test@example.invalid", DateTimeOffset.UtcNow);
                repository.Commit("initial", signature, signature, new LibGit2Sharp.CommitOptions { AllowEmptyCommit = true });
            }

            var settings = A.Fake<IAppSettingsService>();
            A.CallTo(() => settings.GitExecutablePath).Returns(string.Empty);
            var commander = new ProcessExecutingGitCommander(NullLogger.Instance, settings, new FileSystem());
            var cancellationToken = TestContext.Current.CancellationToken;
            await commander.CommandAsync(primaryPath, cancellationToken, "worktree", "add", "-b", "feature", worktreePath);
            var reader = new GitWorktreeReader(commander);

            var fromPrimary = await reader.ReadAsync(primaryPath, cancellationToken);
            var fromWorktree = await reader.ReadAsync(worktreePath, cancellationToken);

            fromPrimary.Should().HaveCount(2);
            Path.GetFullPath(fromPrimary[0].Path).Should().Be(primaryPath);
            Path.GetFullPath(fromPrimary[1].Path).Should().Be(worktreePath);
            fromPrimary[1].Branch.Should().Be("refs/heads/feature");
            fromWorktree.Should().Equal(fromPrimary);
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
    public async Task ReadAsync_ShouldRequestNulDelimitedWorktreesAndPreservePaths()
    {
        var commander = A.Fake<IGitCommander>();
        A.CallTo(() => commander.CommandAsync(A<string>._, A<CancellationToken>._, A<string[]>._))
            .Returns("worktree C:/repos/main\0HEAD abc\0branch refs/heads/main\0\0"
                + "worktree C:/repos/feature space\nname\0HEAD def\0detached\0locked in use\0\0"
                + "worktree C:/repos/missing\0HEAD abc\0branch refs/heads/old\0prunable missing\0\0");
        var reader = new GitWorktreeReader(commander);

        var result = await reader.ReadAsync(@"C:\repos\main", TestContext.Current.CancellationToken);

        result.Should().HaveCount(3);
        result[0].IsPrimary.Should().BeTrue();
        result[0].Branch.Should().Be("refs/heads/main");
        result[1].Path.Should().Be("C:/repos/feature space\nname");
        result[1].IsPrimary.Should().BeFalse();
        result[1].IsDetached.Should().BeTrue();
        result[1].IsLocked.Should().BeTrue();
        result[2].IsPrunable.Should().BeTrue();
        A.CallTo(() => commander.CommandAsync(
            @"C:\repos\main", A<CancellationToken>._,
            A<string[]>.That.Matches(args => args.SequenceEqual(new[] { "worktree", "list", "--porcelain", "-z" }))))
            .MustHaveHappenedOnceExactly();
    }

    [Fact]
    public void Parse_ShouldAcceptBarePrimaryAndUnknownAttributes()
    {
        var result = GitWorktreeReader.Parse(
            "worktree C:/repos/main.git\0bare\0future-attribute value\0\0"
            + "worktree C:/repos/feature\0HEAD abc\0branch refs/heads/feature\0\0",
            CancellationToken.None);

        result.Should().HaveCount(2);
        result[0].IsPrimary.Should().BeTrue();
        result[0].IsBare.Should().BeTrue();
        result[1].IsPrimary.Should().BeFalse();
    }

    [Fact]
    public void Parse_ShouldReadOnlyTheProvidedSpan()
    {
        const string output = "prefixworktree C:/repos/main\0branch refs/heads/main\0\0suffix";

        var result = GitWorktreeReader.Parse(output.AsSpan(6, output.Length - 12), CancellationToken.None);

        result.Should().ContainSingle();
        result[0].Path.Should().Be("C:/repos/main");
        result[0].Branch.Should().Be("refs/heads/main");
    }

    [Theory]
    [InlineData("locked", true, false)]
    [InlineData("locked reason", true, false)]
    [InlineData("locked-other", false, false)]
    [InlineData("prunable", false, true)]
    [InlineData("prunable reason", false, true)]
    [InlineData("prunable-other", false, false)]
    public void Parse_ShouldRecognizeExactFlagsOrFlagsWithReasons(string attribute, bool isLocked, bool isPrunable)
    {
        var result = GitWorktreeReader.Parse($"worktree C:/repos/main\0{attribute}\0\0", CancellationToken.None);

        result[0].IsLocked.Should().Be(isLocked);
        result[0].IsPrunable.Should().Be(isPrunable);
    }

    [Theory]
    [InlineData("")]
    [InlineData("worktree C:/repos/main")]
    [InlineData("worktree C:/repos/main\0")]
    [InlineData("worktree \0\0")]
    [InlineData("branch refs/heads/main\0\0")]
    [InlineData("worktree C:/repos/main\0worktree C:/repos/other\0\0")]
    [InlineData("worktree C:/repos/main\0branch \0\0")]
    [InlineData("worktree C:/repos/main\0branch refs/heads/a\0branch refs/heads/b\0\0")]
    public void Parse_ShouldRejectIncompleteOrMalformedOutput(string output)
    {
        Action parse = () => GitWorktreeReader.Parse(output, CancellationToken.None);

        parse.Should().Throw<GitCommandException>();
    }

    [Fact]
    public void Parse_ShouldHonorCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Action parse = () => GitWorktreeReader.Parse("worktree C:/repos/main\0\0", cts.Token);

        parse.Should().Throw<OperationCanceledException>();
    }
}
