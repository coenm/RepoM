namespace RepoM.Api.Tests.Git;

using System;
using System.IO;
using System.IO.Abstractions;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.Common;
using RepoM.Api.Git.ProcessExecution;
using RepoM.Core.Plugin.Repository;
using Xunit;

public class ProcessExecutingGitCommanderTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task EmptyPath_UsesGitFromPath(string? path)
    {
        var commander = Create(path);

        string output = await commander.CommandAsync(Environment.CurrentDirectory, CancellationToken.None, "version");

        output.Should().StartWith("git version ");
    }

    [Fact]
    public async Task ConfiguredPath_IsUsedForBothCommandTypes()
    {
        string executable = Path.Combine(Environment.SystemDirectory, "where.exe");
        var commander = Create(Path.GetRelativePath(Environment.CurrentDirectory, executable));
        var repository = A.Fake<IRepository>();
        A.CallTo(() => repository.Path).Returns(Environment.SystemDirectory);

        string asyncOutput = await commander.CommandAsync(Environment.SystemDirectory, CancellationToken.None, "where");
        string syncOutput = commander.Command(repository, "where");

        asyncOutput.Should().ContainEquivalentOf(executable);
        syncOutput.Should().ContainEquivalentOf(executable);
    }

    [Fact]
    public async Task CommandInGitDirectoryAsync_ShouldResolveRelativeBareRepositoryPath()
    {
        var directory = Directory.CreateTempSubdirectory("RepoM-bare-git-tests-");
        try
        {
            LibGit2Sharp.Repository.Init(directory.FullName, isBare: true);
            var commander = Create(null);
            var relativePath = Path.GetRelativePath(Environment.CurrentDirectory, directory.FullName);

            var output = await commander.CommandInGitDirectoryAsync(
                relativePath, TestContext.Current.CancellationToken, "rev-parse", "--is-bare-repository");

            output.Trim().Should().Be("true");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("missing-git-executable.exe")]
    [InlineData(" ")]
    public void InvalidPath_FailsWhenCommanderIsCreated(string path)
    {
        Action create = () => Create(path);

        create.Should().Throw<FileNotFoundException>().WithMessage("*GitExecutablePath*");
    }

    [Fact]
    public void DirectoryPath_FailsWhenCommanderIsCreated()
    {
        Action create = () => Create(Environment.SystemDirectory);

        create.Should().Throw<FileNotFoundException>().WithMessage("*GitExecutablePath*");
    }

    private static ProcessExecutingGitCommander Create(string? path)
    {
        var settings = A.Fake<IAppSettingsService>();
        A.CallTo(() => settings.GitExecutablePath).Returns(path!);
        return new ProcessExecutingGitCommander(NullLogger.Instance, settings, new FileSystem());
    }
}
