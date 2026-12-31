namespace RepoM.Api.Tests.RepositoryActions.Executors;

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.RepositoryActions.Executors;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;
using Xunit;

public class VisualizedProcessCommandExecutorTests
{
    private readonly RecordingVisualizer _visualizer = new();
    private readonly IRepository _repository = A.Fake<IRepository>();

    [Fact]
    public void Execute_CapturesBothStreamsAndKeepsFailedOutputBounded()
    {
        var executor = new VisualizedProcessCommandExecutor([_visualizer,], NullLogger.Instance);
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var command = new VisualizedProcessRepositoryCommand(
            "Capture", shell,
            "-NoProfile -NonInteractive -Command \"[Console]::Out.Write(('o' * 65537) + 'last'); [Console]::Error.Write('e' * 65537); exit 7\"",
            "test", new ProcessVisualizationOptions());

        executor.Execute(_repository, command);

        var result = _visualizer.Result.Should().BeOfType<ProcessActionResult>().Subject;
        result.Succeeded.Should().BeFalse();
        result.ExitCode.Should().Be(7);
        result.StandardOutput.Should().Be(new string('o', 65532) + "last");
        result.StandardError.Should().Be(new string('e', 65536));
        result.OutputTruncated.Should().BeTrue();
        result.Error.Should().BeNull();
    }

    [Fact]
    public void Execute_DoesNotShowSuccessfulProcessByDefault()
    {
        var executor = new VisualizedProcessCommandExecutor([_visualizer,], NullLogger.Instance);
        var command = new VisualizedProcessRepositoryCommand(
            "Success", Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 0", "test", new ProcessVisualizationOptions());

        executor.Execute(_repository, command);

        _visualizer.Result.Should().BeNull();
    }

    [Fact]
    public void Execute_StartsInRepositoryDirectory()
    {
        var executor = new VisualizedProcessCommandExecutor([_visualizer,], NullLogger.Instance);
        A.CallTo(() => _repository.Path).Returns(Environment.SystemDirectory);
        var command = new VisualizedProcessRepositoryCommand(
            "Directory", Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c cd", "test",
            new ProcessVisualizationOptions { ShowOnSuccess = true, });

        executor.Execute(_repository, command);

        var result = _visualizer.Result.Should().BeOfType<ProcessActionResult>().Subject;
        result.StandardOutput.Trim().Should().BeEquivalentTo(Environment.SystemDirectory);
    }

    [Fact]
    public void Execute_ShowsStartFailureWithoutAnExitCode()
    {
        var executor = new VisualizedProcessCommandExecutor([_visualizer,], NullLogger.Instance);
        var command = new VisualizedProcessRepositoryCommand(
            "Missing", Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe"), string.Empty, "test", new ProcessVisualizationOptions());

        executor.Execute(_repository, command);

        var result = _visualizer.Result.Should().BeOfType<ProcessActionResult>().Subject;
        result.ExitCode.Should().BeNull();
        result.Error.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Execute_ReportsAnIncompleteCaptureWhenAChildKeepsTheStreamsOpen()
    {
        string readyName = $"RepoM-Ready-{Guid.NewGuid():N}";
        string releaseName = $"RepoM-Release-{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
        using var release = new EventWaitHandle(false, EventResetMode.ManualReset, releaseName);
        var childScript = $$"""
            $ErrorActionPreference = 'Stop'
            $ready = [Threading.EventWaitHandle]::OpenExisting('{{readyName}}')
            $release = [Threading.EventWaitHandle]::OpenExisting('{{releaseName}}')
            [Console]::Out.WriteLine('child ready')
            [Console]::Out.Flush()
            $null = $ready.Set()
            $null = $release.WaitOne([TimeSpan]::FromSeconds(60))
            """;
        string childCommand = Convert.ToBase64String(Encoding.Unicode.GetBytes(childScript));
        var parentScript = $$"""
            $ErrorActionPreference = 'Stop'
            $ready = [Threading.EventWaitHandle]::OpenExisting('{{readyName}}')
            Start-Process -FilePath "$PSHOME\powershell.exe" -NoNewWindow -ArgumentList '-NoProfile -NonInteractive -EncodedCommand {{childCommand}}'
            if (!$ready.WaitOne([TimeSpan]::FromSeconds(30))) { exit 91 }
            exit 0
            """;
        var executor = new VisualizedProcessCommandExecutor([_visualizer], NullLogger.Instance);
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var command = new VisualizedProcessRepositoryCommand(
            "Inherited streams", shell,
            "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(parentScript)),
            "test", new ProcessVisualizationOptions { ShowOnSuccess = true, });

        try
        {
            executor.Execute(_repository, command);
        }
        finally
        {
            release.Set();
        }

        var result = _visualizer.Result.Should().BeOfType<ProcessActionResult>().Subject;
        result.ExitCode.Should().Be(0, "the parent should exit after the child signals readiness");
        result.OutputTruncated.Should().BeTrue();
        result.Error.Should().Be("An output stream remained open after the process exited.");
    }

    [Theory]
    [InlineData(0, true, false, true)]
    [InlineData(0, false, true, false)]
    [InlineData(7, false, true, true)]
    [InlineData(7, true, false, false)]
    [InlineData(0, true, true, true)]
    public void Execute_PreparesSessionBeforeStartingAndAlwaysDisposesIt(int exitCode, bool showOnSuccess, bool showOnFailure, bool expectShown)
    {
        var visualizer = A.Fake<IProcessActionSessionVisualizer>();
        var session = A.Fake<IProcessActionVisualizationSession>();
        var options = new ProcessVisualizationOptions { ShowOnSuccess = showOnSuccess, ShowOnFailure = showOnFailure, };
        var command = new VisualizedProcessRepositoryCommand(
            "Session", Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c echo %REPOM_SESSION_TEST% & exit {exitCode}", "TEST", options);
        A.CallTo(() => visualizer.Name).Returns("test");
        A.CallTo(() => visualizer.Prepare(A<ProcessStartInfo>._, command.Name, options))
            .Invokes((ProcessStartInfo startInfo, string _, ProcessVisualizationOptions _) => startInfo.Environment["REPOM_SESSION_TEST"] = "from session")
            .Returns(session);
        var executor = new VisualizedProcessCommandExecutor([visualizer,], NullLogger.Instance);

        executor.Execute(_repository, command);

        var calls = Fake.GetCalls(session).Where(call => call.Method.Name != nameof(IProcessActionVisualizationSession.UpdateOutput)).ToArray();
        calls.Select(call => call.Method.Name).Should().Equal(expectShown ? ["Show", "Dispose"] : ["Dispose"]);
        if (!showOnSuccess || !showOnFailure)
        {
            Fake.GetCalls(session).Should().NotContain(call => call.Method.Name == nameof(IProcessActionVisualizationSession.UpdateOutput));
        }

        if (expectShown)
        {
            var result = calls.First().Arguments[0].Should().BeOfType<ProcessActionResult>().Subject;
            result.ExitCode.Should().Be(exitCode);
            result.StandardOutput.Trim().Should().Be("from session");
        }
    }

    [Fact]
    public void Execute_StreamsBoundedSnapshotsAndFlushesBothStreamsBeforeShowingTheResult()
    {
        var visualizer = A.Fake<IProcessActionSessionVisualizer>();
        var session = A.Fake<IProcessActionVisualizationSession>();
        var updates = new ConcurrentQueue<(string Text, bool IsError, bool Truncated)>();
        A.CallTo(() => visualizer.Name).Returns("test");
        A.CallTo(() => visualizer.Prepare(A<ProcessStartInfo>._, A<string>._, A<ProcessVisualizationOptions>._)).Returns(session);
        A.CallTo(() => session.UpdateOutput(A<string>._, A<bool>._, A<bool>._))
            .Invokes((string text, bool isError, bool truncated) => updates.Enqueue((text, isError, truncated)));
        var executor = new VisualizedProcessCommandExecutor([visualizer], NullLogger.Instance);
        var shell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        var command = new VisualizedProcessRepositoryCommand("Live capture", shell,
            "-NoProfile -NonInteractive -Command \"[Console]::Out.Write(('o' * 65537) + 'last'); [Console]::Error.Write('e' * 65537); exit 7\"",
            "test", new ProcessVisualizationOptions { ShowOnSuccess = true, });

        executor.Execute(_repository, command);

        updates.Should().NotBeEmpty().And.OnlyContain(update => update.Text.Length <= 65536);
        updates.Last(update => !update.IsError).Should().Be((new string('o', 65532) + "last", false, true));
        updates.Last(update => update.IsError).Should().Be((new string('e', 65536), true, true));
        Fake.GetCalls(session).TakeLast(2).Select(call => call.Method.Name).Should().Equal("Show", "Dispose");
    }

    [Theory]
    [InlineData(0, "found none")]
    [InlineData(2, "found multiple")]
    public void Execute_RequiresExactlyOneMatchingVisualizer(int matches, string expectedError)
    {
        var executor = new VisualizedProcessCommandExecutor(Enumerable.Repeat(_visualizer, matches), NullLogger.Instance);
        var command = new VisualizedProcessRepositoryCommand("Invalid", "unused.exe", "", "test", new ProcessVisualizationOptions());

        var act = () => executor.Execute(_repository, command);

        act.Should().Throw<InvalidOperationException>().WithMessage($"*{expectedError}*");
    }

    [Theory]
    [InlineData(-0.1, 0)]
    [InlineData(1.1, 0)]
    [InlineData(0.5, -1)]
    public void Execute_RejectsInvalidPresentationOptions(double opacity, int closeAfterSeconds)
    {
        var executor = new VisualizedProcessCommandExecutor([_visualizer,], NullLogger.Instance);
        var command = new VisualizedProcessRepositoryCommand("Invalid", "unused.exe", "", "test",
            new ProcessVisualizationOptions { Opacity = opacity, CloseAfterSeconds = closeAfterSeconds, });

        var act = () => executor.Execute(_repository, command);

        act.Should().Throw<InvalidOperationException>().WithMessage("*invalid visualizer options*");
        _visualizer.Result.Should().BeNull();
    }

    private sealed class RecordingVisualizer : IProcessActionVisualizer
    {
        public string Name => "test";

        public ProcessActionResult? Result { get; private set; }

        public void Show(ProcessActionResult result, ProcessVisualizationOptions options) => Result = result;
    }
}
