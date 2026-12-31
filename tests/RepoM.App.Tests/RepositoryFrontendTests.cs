namespace RepoM.App.Tests;

using RepoM.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Input;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.ActionMenu.Interface.UserInterface;
using Meziantou.Xunit.v3;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Api.Common;
using RepoM.Api.Git;
using RepoM.Api.RepositoryActions.Executors;
using RepoM.Api.QuickFilter;
using RepoM.UI.Controls;
using RepoM.UI.Plugins;
using RepoM.UI.RepositoryActions;
using RepoM.UI.RepositoryFiltering;
using RepoM.UI.RepositoryOrdering;
using RepoM.UI.Services;
using RepoM.App.Tests.ViewModels;
using RepoM.UI.Themes;
using RepoM.UI.ViewModels;
using RepoM.Core.Plugin.Common;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;
using RepoM.Core.Plugin.RepositoryFiltering;
using RepoM.Core.Plugin.RepositoryFiltering.Clause;
using RepoM.Core.Repositories;
using RepoM.Core.Repositories.Favorite;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Store;
using RepoM.App.Tests.TestFramework;
using Xunit;

[DisableParallelization]
[Collection(RepositoryWpfStaCollection.Name)]
public class RepositoryFrontendTests
{
    private readonly RepositoryWpfStaFixture _wpf;

    public RepositoryFrontendTests(RepositoryWpfStaFixture wpf)
    {
        _wpf = wpf;
    }

    private Task RunOnWpfDispatcherAsync(Func<Task> action) => _wpf.RunAsync(action);

    [WpfFact]
    public Task DotNetTestAction_DisplaysMissingProjectsAsAFailure()
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var visualizer = new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance);
            using var container = new SimpleInjector.Container();
            container.RegisterInstance<ICommandExecutor<RepoM.Plugin.DotNetTestResults.DotNetTestCommand>>(
                new RepoM.Plugin.DotNetTestResults.DotNetTestCommandExecutor(visualizer, NullLogger.Instance));
            container.RegisterDecorator(typeof(ICommandExecutor<>), typeof(RepoM.Api.RepositoryActions.Decorators.LoggerCommandExecutorDecorator<>),
                SimpleInjector.Lifestyle.Singleton);
            var executor = new ActionExecutor(container, NullLogger.Instance);
            var repository = A.Fake<RepoM.Core.Plugin.Repository.IRepository>();
            A.CallTo(() => repository.Path).Returns(AppContext.BaseDirectory);
            var command = new RepoM.Plugin.DotNetTestResults.DotNetTestCommand("No test projects", "", ["Missing.Tests.csproj"],
                "Release", true, "", new ProcessVisualizationOptions { ShowOnSuccess = true, CloseAfterSeconds = 0, });
            var dispatched = await Task.Run(() => executor.Execute(repository, command), TestContext.Current.CancellationToken);
            dispatched.Should().BeTrue();
            var window = Application.Current.Windows.Cast<Window>().Single(w => w.Title == command.Name);
            try
            {
                var runner = RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(window)!;
                runner.Status.Text.Should().Be("No projects matched: Missing.Tests.csproj");
                runner.IsOutputVisible.Should().BeTrue("without test results the output explains what went wrong");
                RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.TextOf(runner.Output)
                    .Should().Contain("No projects matched: Missing.Tests.csproj");
            }
            finally
            {
                window.Close();
            }
        });
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MtpVisualizer_ShouldShowLiveTestsInATreeAndKeepTheWindowForFinalDetails(bool dismissLiveWindow)
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var token = TestContext.Current.CancellationToken;
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var visualizer = new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance);
            var startInfo = new System.Diagnostics.ProcessStartInfo("dotnet", """test --report-trx --results-directory "{repom-results}" """);
            var options = new ProcessVisualizationOptions { ShowOnSuccess = true, CloseAfterSeconds = 0, };
            const string ACTION_NAME = "MTP live test";
            var session = visualizer.Prepare(startInfo, ACTION_NAME, options);
            var eventsDirectory = startInfo.Environment[RepoM.MtpReporter.TestEvent.DIRECTORY_VARIABLE]!;
            try
            {
                startInfo.Arguments.Should().Contain(Path.Combine(Path.GetDirectoryName(eventsDirectory)!, "trx"));
                var live = Application.Current.Windows.Cast<Window>().Single(window => window.Title == ACTION_NAME);
                var runner = RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(live)!;
                runner.Activity.IsIndeterminate.Should().BeTrue();
                runner.Activity.Visibility.Should().Be(Visibility.Visible);
                runner.Status.Text.Should().Be(translations.Translate("ProcessVisualizerRunning"));
                live.ResizeMode.Should().Be(ResizeMode.CanResize);
                var eventsFile = Path.Combine(eventsDirectory, "module.jsonl");
                if (dismissLiveWindow)
                {
                    await File.WriteAllTextAsync(eventsFile, """{"Version":1,"Id":""", token);
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                    live.IsVisible.Should().BeTrue();
                    runner.Items().Should().BeEmpty();
                }

                var update = new RepoM.MtpReporter.TestEvent(1, "1", "Module / SampleTest", "Running", null)
                {
                    Module = "Module", DisplayName = "SampleTest", Namespace = "Samples", TypeName = "SampleTests", MethodName = "SampleTest",
                };
                await File.WriteAllTextAsync(eventsFile, System.Text.Json.JsonSerializer.Serialize(update) + "\n", token);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                RepoM.Plugin.DotNetTestResults.MtpTestNode? Test() => runner.Items()
                    .Select(item => (RepoM.Plugin.DotNetTestResults.MtpTestNode)item.Tag)
                    .SingleOrDefault(node => node.Test is not null);
                while (Test()?.Outcome != RepoM.Plugin.DotNetTestResults.MtpTestOutcome.Running)
                {
                    await Task.Delay(20, timeout.Token);
                }

                runner.Items().Select(item => ((RepoM.Plugin.DotNetTestResults.MtpTestNode)item.Tag).Label)
                    .Should().BeEquivalentTo("Module", "Samples", "SampleTests", "SampleTest");
                runner.Status.Text.Should().Be(translations.Translate("MtpTestsCompleted", 0));
                var failure = update with { State = "Failed", Details = "Full failure", Message = "Example failure", };
                await File.AppendAllTextAsync(eventsFile, System.Text.Json.JsonSerializer.Serialize(failure) + "\n", token);
                while (Test()?.Outcome != RepoM.Plugin.DotNetTestResults.MtpTestOutcome.Failed)
                {
                    await Task.Delay(20, timeout.Token);
                }

                runner.Status.Text.Should().Be(translations.Translate("MtpTestsCompleted", 1));

                if (dismissLiveWindow)
                {
                    live.Close();
                    session.UpdateOutput("Output after dismissal", false, false);
                    var anotherUpdate = update with { Id = "2", DisplayName = "Another test", MethodName = "AnotherTest", };
                    await File.AppendAllTextAsync(eventsFile, System.Text.Json.JsonSerializer.Serialize(anotherUpdate) + "\n", token);
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
                    Application.Current.Windows.Cast<Window>().Should().NotContain(window => window.Title == ACTION_NAME);
                }
                else
                {
                    Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(eventsDirectory)!, "trx"));
                }

                await Task.Run(() => session.Show(new ProcessActionResult(ACTION_NAME, @"C:\repo", 2, "", "", false, null)), token);
                var final = Application.Current.Windows.Cast<Window>().Single(window => window.Title == ACTION_NAME);
                if (dismissLiveWindow)
                {
                    final.Should().NotBeSameAs(live);
                }
                else
                {
                    final.Should().BeSameAs(live, "the live runner window turns into the result window");
                }

                var result = RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(final)!;
                result.Activity.Visibility.Should().Be(Visibility.Collapsed);
                result.Status.Text.Should().Be(translations.Translate("MtpRunnerStatusFailed", 1, dismissLiveWindow ? 2 : 1));
                result.DetailsTitle.Text.Should().Be("Samples.SampleTests.SampleTest", "the first failure is selected automatically");
                RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.TextOf(result.Details).Should().Contain("Example failure");

                var test = result.Items().Single(item => ((RepoM.Plugin.DotNetTestResults.MtpTestNode)item.Tag).Label == "SampleTest");
                result.SelectFilter(RepoM.Plugin.DotNetTestResults.MtpTestOutcome.Passed);
                test.Visibility.Should().Be(Visibility.Collapsed);
                result.SelectFilter(RepoM.Plugin.DotNetTestResults.MtpTestOutcome.Failed);
                test.Visibility.Should().Be(Visibility.Visible);
                result.SelectFilter(null);
                result.Search("does not exist");
                test.Visibility.Should().Be(Visibility.Collapsed);
                result.Search("sampletests");
                test.Visibility.Should().Be(Visibility.Visible, "matching a class shows its tests");
            }
            finally
            {
                await Task.Run(session.Dispose, CancellationToken.None);
                foreach (var window in Application.Current.Windows.Cast<Window>().Where(window => window.Title == ACTION_NAME).ToArray())
                {
                    window.Close();
                }
            }

            Directory.Exists(eventsDirectory).Should().BeFalse();
        });
    }

    [WpfFact]
    public Task MtpVisualizer_PrefersTrxDetailsAndShowsNonSelectableOutputAfterRunnerError()
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var visualizer = new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance);
            var startInfo = new System.Diagnostics.ProcessStartInfo("dotnet");
            var options = new ProcessVisualizationOptions { CloseAfterSeconds = 0, Selectable = false, };
            const string ACTION_NAME = "MTP capture warning";
            using var session = visualizer.Prepare(startInfo, ACTION_NAME, options);
            var eventsDirectory = startInfo.Environment[RepoM.MtpReporter.TestEvent.DIRECTORY_VARIABLE]!;
            var trxDirectory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(eventsDirectory)!, "trx"));
            var token = TestContext.Current.CancellationToken;
            await File.WriteAllTextAsync(Path.Combine(eventsDirectory, "events.jsonl"),
                """{"Version":1,"Id":"1","Name":"Live only","State":"Running"}""", token);
            await File.WriteAllTextAsync(Path.Combine(trxDirectory.FullName, "final.trx"), """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <Results>
                    <UnitTestResult testName="Final result" outcome="Failed">
                      <Output><ErrorInfo><Message>From TRX</Message></ErrorInfo></Output>
                    </UnitTestResult>
                  </Results>
                </TestRun>
                """, token);
            const string OUTPUT = """
                Test run summary: Zero tests ran
                  error: 1
                  total: 0
                  failed: 0
                  succeeded: 0
                  skipped: 0
                  duration: 1s
                """;
            session.Show(new ProcessActionResult(ACTION_NAME, @"C:\repo", 8, OUTPUT, "", true, "Capture warning"));
            var window = Application.Current.Windows.Cast<Window>().Single(w => w.Title == ACTION_NAME);
            try
            {
                var runner = RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(window)!;
                runner.Info.Text.Should().Contain(translations.Translate("MtpSummaryRunErrors", 1));
                runner.Status.Text.Should().Be(translations.Translate("MtpRunnerStatusFailed", 1, 1));
                runner.Items().Select(item => ((RepoM.Plugin.DotNetTestResults.MtpTestNode)item.Tag).Label)
                    .Should().Contain("Final result").And.NotContain("Live only");
                runner.DetailsTitle.Text.Should().Be("Final result");
                runner.Details.Should().BeOfType<ScrollViewer>();
                RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.TextOf(runner.Details).Should().Contain("From TRX");
                runner.Output.Should().BeOfType<ScrollViewer>();
                RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.TextOf(runner.Output)
                    .Should().Contain("Capture warning").And.Contain(translations.Translate("ProcessVisualizerTruncated"));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [WpfFact]
    public Task MtpVisualizer_LogsWhenLiveUpdatesAndCleanupCannotComplete()
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var logger = A.Fake<ILogger>();
            var visualizer = new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, logger);
            var startInfo = new System.Diagnostics.ProcessStartInfo("dotnet");
            var session = visualizer.Prepare(startInfo, "MTP interrupted", new ProcessVisualizationOptions { ShowOnSuccess = true, });
            var eventsDirectory = startInfo.Environment[RepoM.MtpReporter.TestEvent.DIRECTORY_VARIABLE]!;
            var runDirectory = Path.GetDirectoryName(eventsDirectory)!;
            try
            {
                using var lockedFile = File.Create(Path.Combine(runDirectory, "locked.tmp"));
                try
                {
                    Directory.Delete(eventsDirectory);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    while (!LoggedWarning("Live test updates stopped"))
                    {
                        await Task.Delay(20, timeout.Token);
                    }
                }
                finally
                {
                    await Task.Run(session.Dispose, CancellationToken.None);
                }

                LoggedWarning("Could not remove temporary test artifacts").Should().BeTrue();
                Application.Current.Windows.Cast<Window>().Should().NotContain(window => window.Title == "MTP interrupted");
            }
            finally
            {
                Directory.Delete(runDirectory, recursive: true);
            }

            bool LoggedWarning(string message) => Fake.GetCalls(logger).Any(call => call.Method.Name == nameof(ILogger.Log)
                && call.Arguments.Get<LogLevel>(0) == LogLevel.Warning
                && call.Arguments[2]?.ToString()?.Contains(message, StringComparison.Ordinal) == true);
        });
    }

    [WpfTheory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ProcessVisualizer_ShowsOutputBeforeProcessExitWithoutAReporter(bool useMtp, bool selectable)
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var directory = Directory.CreateTempSubdirectory("repom-live-output-");
            var releaseFile = Path.Combine(directory.FullName, "release");
            var token = TestContext.Current.CancellationToken;
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var console = new ConsoleProcessActionVisualizer(dispatcher, translations);
            IProcessActionVisualizer visualizer = useMtp
                ? new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance)
                : console;
            var executor = new VisualizedProcessCommandExecutor([visualizer], NullLogger.Instance);
            var repository = A.Fake<RepoM.Core.Plugin.Repository.IRepository>();
            A.CallTo(() => repository.Path).Returns(directory.FullName);
            var script = """
                [Console]::Out.Write('stdout partial'); [Console]::Out.Flush()
                [Console]::Error.Write('stderr partial'); [Console]::Error.Flush()
                $deadline = [DateTime]::UtcNow.AddSeconds(20)
                while (!(Test-Path -LiteralPath 'release') -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 50 }
                if (!(Test-Path -LiteralPath 'release')) { exit 90 }
                [Console]::Out.Write('-done')
                exit 0
                """;
            const string ACTION_NAME = "Live output before process exit";
            var command = new VisualizedProcessRepositoryCommand(ACTION_NAME,
                Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"),
                "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)),
                visualizer.Name, new ProcessVisualizationOptions
                {
                    ShowOnSuccess = true,
                    CloseAfterSeconds = 1,
                    Selectable = selectable,
                });
            var execution = Task.Run(() => executor.Execute(repository, command), token);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                while (!Application.Current.Windows.Cast<Window>().Any(window => window.Title == ACTION_NAME))
                {
                    await Task.Delay(20, timeout.Token);
                }

                var live = Application.Current.Windows.Cast<Window>().Single(window => window.Title == ACTION_NAME);
                live.ShowActivated.Should().BeFalse();
                var runner = useMtp ? RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(live)! : null;
                var content = live.Content as DockPanel;
                if (runner is null)
                {
                    content!.Children.OfType<ProgressBar>().Single().IsIndeterminate.Should().BeTrue();
                    content.Children.OfType<TextBlock>().Single().Text.Should().Be(translations.Translate("ProcessVisualizerRunning"));
                }
                else
                {
                    runner.Activity.IsIndeterminate.Should().BeTrue();
                    runner.Status.Text.Should().Be(translations.Translate("ProcessVisualizerRunning"));
                }

                string Output() => runner is not null
                    ? RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.TextOf(runner.Output)
                    : selectable
                        ? content!.Children.OfType<TextBox>().Single().Text
                        : ((TextBlock)content!.Children.OfType<ScrollViewer>().Single().Content).Text;
                while (!Output().Contains("stdout partial", StringComparison.Ordinal) || !Output().Contains("stderr partial", StringComparison.Ordinal))
                {
                    await Task.Delay(20, timeout.Token);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(1200), timeout.Token);
                live.IsVisible.Should().BeTrue("automatic closing must only start after completion");
                execution.IsCompleted.Should().BeFalse("the child is waiting for the release file");
                await File.WriteAllTextAsync(releaseFile, "", timeout.Token);
                await execution.WaitAsync(timeout.Token);
                var final = Application.Current.Windows.Cast<Window>().Single(window => window.Title == ACTION_NAME);
                string finalText;
                if (runner is not null)
                {
                    final.Should().BeSameAs(live);
                    runner.Activity.Visibility.Should().Be(Visibility.Collapsed);
                    runner.Output.Should().BeOfType(selectable ? typeof(TextBox) : typeof(ScrollViewer));
                    finalText = Output();
                }
                else
                {
                    live.IsVisible.Should().BeFalse();
                    var finalContent = final.Content.Should().BeOfType<DockPanel>().Subject;
                    finalContent.Children.OfType<ProgressBar>().Should().BeEmpty();
                    finalText = selectable
                        ? finalContent.Children.OfType<TextBox>().Single().Text
                        : ((TextBlock)finalContent.Children.OfType<ScrollViewer>().Single().Content).Text;
                }

                finalText.Should().Contain("stdout partial-done").And.Contain("stderr partial");
            }
            finally
            {
                await File.WriteAllTextAsync(releaseFile, "", CancellationToken.None);
                await execution;
                foreach (var window in Application.Current.Windows.Cast<Window>().Where(window => window.Title == ACTION_NAME).ToArray())
                {
                    window.Close();
                }

                directory.Delete(recursive: true);
            }
        });
    }

    [WpfTheory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public Task ProcessVisualizer_ShouldDisplayOutputAndCloseAutomatically(bool showMtpSummary, bool startFailed)
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => action());
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var console = new ConsoleProcessActionVisualizer(dispatcher, translations);
            IProcessActionVisualizer sut = showMtpSummary
                ? new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance)
                : console;
            const string OUTPUT = """
                Test run summary: Failed!
                  total: 6
                  failed: 2
                  succeeded: 3
                  skipped: 1
                  duration: 1s
                """;
            var result = startFailed
                ? new ProcessActionResult("Process visualizer test", @"C:\repo", null, "", "", false, "File not found")
                : new ProcessActionResult("Process visualizer test", @"C:\repo", 1, OUTPUT, "stderr example", false, null);
            sut.Show(result, new ProcessVisualizationOptions { CloseAfterSeconds = 1, });

            var window = Application.Current.Windows.Cast<Window>().Single(w => w.Title == result.ActionName);
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.Closed += (_, _) => closed.TrySetResult();
            try
            {
                window.ShowActivated.Should().BeFalse();
                var runner = showMtpSummary ? RepoM.Plugin.DotNetTestResults.MtpTestRunnerWindow.From(window)! : null;
                var content = window.Content as DockPanel;
                var output = runner is null
                    ? content!.Children.OfType<TextBox>().Single()
                    : runner.Output.Should().BeOfType<TextBox>().Subject;
                output.IsReadOnly.Should().BeTrue();
                if (startFailed)
                {
                    output.Text.Should().Be("File not found");
                    content!.Children.OfType<TextBlock>().Single().Text.Should().Contain(translations.Translate("ProcessVisualizerStartFailed"));
                }
                else
                {
                    output.Text.Should().Contain(result.StandardOutput).And.Contain(result.StandardError);
                }

                if (runner is not null)
                {
                    runner.Status.Text.Should().Be(translations.Translate("MtpRunnerStatusFailed", 2, 6));
                    runner.IsOutputVisible.Should().BeTrue("there are no per-test results to show");
                    var bar = runner.OutcomeBar;
                    window.UpdateLayout();
                    bar.ActualWidth.Should().BePositive();
                    var segments = bar.Children.OfType<Border>().ToArray();
                    segments.Select(segment => ((SolidColorBrush)segment.Background).Color).Should().Equal(
                        Color.FromRgb(46, 160, 67), Color.FromRgb(218, 54, 51), Color.FromRgb(128, 135, 143));
                    segments[0].ActualWidth.Should().BeApproximately(bar.ActualWidth / 2, 1);
                    segments[1].ActualWidth.Should().BeApproximately(bar.ActualWidth / 3, 1);
                    segments[2].ActualWidth.Should().BeApproximately(bar.ActualWidth / 6, 1);
                }
                else
                {
                    content!.Children.OfType<StackPanel>().Should().BeEmpty();
                }

                await closed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
                window.IsVisible.Should().BeFalse();
            }
            finally
            {
                if (window.IsVisible)
                {
                    window.Close();
                }
            }
        });
    }

    [WpfTheory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    public Task ProcessVisualizer_DoesNotShowLiveOutputWhenEitherOutcomeIsDisabled(bool useMtp, bool showOnSuccess, bool showOnFailure)
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var dispatcher = A.Fake<IThreadDispatcher>();
            A.CallTo(() => dispatcher.Invoke(A<Action>._)).Invokes((Action action) => Application.Current.Dispatcher.Invoke(action));
            var translations = new RepoM.UI.i18n.ResourceDictionaryTranslationService();
            var console = new ConsoleProcessActionVisualizer(dispatcher, translations);
            IProcessActionSessionVisualizer visualizer = useMtp
                ? new RepoM.Plugin.DotNetTestResults.MtpTestVisualizer(translations, dispatcher, NullLogger.Instance)
                : console;
            const string ACTION_NAME = "Hidden live output";
            using var session = visualizer.Prepare(new System.Diagnostics.ProcessStartInfo("dotnet"), ACTION_NAME,
                new ProcessVisualizationOptions { ShowOnSuccess = showOnSuccess, ShowOnFailure = showOnFailure, });

            session.UpdateOutput("hidden output", false, false);
            await Task.Delay(150, TestContext.Current.CancellationToken);

            Application.Current.Windows.Cast<Window>().Should().NotContain(window => window.Title == ACTION_NAME);
        });
    }

    [WpfTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public Task RepositoryList_ShouldKeepScrolledWorktreeParentVisibleAndOpenItsMenu(string theme)
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var favorites = A.Fake<IFavoriteService>();
            var monitoring = new RepositoryMonitoringStateService();
            var items = new List<RepositoryViewModel>();
            RepositoryViewModel Create(string name, RepositoryViewModel? primary = null)
            {
                var info = new RepositoryInfo
                {
                    Name = name, Path = $@"C:\repos\{name}", SafePath = $"C:/repos/{name}",
                    CurrentBranch = "main", Tags = ["work"],
                    WorktreePrimaryPath = primary?.Path,
                };
                var repository = new RepositoryViewModel(info, favorites, monitoring, monitoring);
                items.Add(repository);
                return repository;
            }

            var firstParent = Create("first");
            var firstChild = Create("feature", firstParent);
            var secondChild = Create("hotfix", firstParent);
            firstParent.RepositoryInfo.WorktreePaths = [firstChild.Path, secondChild.Path];
            var secondParent = Create("second");
            var thirdChild = Create("other-feature", secondParent);
            secondParent.RepositoryInfo.WorktreePaths = [thirdChild.Path];
            for (int index = 0; index < 8; index++)
            {
                Create($"standalone-{index}");
            }

            var monitor = A.Fake<IRepositoryMonitorService>();
            var factory = A.Fake<IUserMenuActionMenuFactory>();
            A.CallTo(() => factory.CreateMenuAsync(A<RepoM.Core.Plugin.Repository.IRepository>._))
                .Returns(MenuEntries());
            var model = new RepositoryListViewModel(monitor,
                new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance), factory,
                NullLogger.Instance, A.Fake<ICommand>())
            {
                ItemsSource = items,
                MenuPrefetchHoverDelay = TimeSpan.FromMilliseconds(-1),
            };
            var repositories = new RepositoryList();
            repositories.Initialize(model);
            foreach (var resource in new[] { $"Themes/Theme.{theme}.xaml", "Themes/RepositoryStyles.xaml", "i18n/en-us.xaml" })
            {
                repositories.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/RepoM.UI;component/{resource}", UriKind.Relative),
                });
            }

            var window = new Window { Content = repositories, Width = 400, Height = 300 };
            Appearance.SetEnableAnimations(window, false);
            try
            {
                window.Show();
                window.UpdateLayout();
                var list = GetComponentInWindow<ListBox>(repositories, "lstRepositories"); 
                var scroll = FindChild<ScrollViewer>(list);
                var header = GetComponentInWindow<Border>(repositories, "StickyRepositoryHeader");
                await ScrollToAsync(0);
                header.Visibility.Should().Be(Visibility.Collapsed);

                var thumb = FindChild<Thumb>(FindChild<ScrollBar>(list));
                double listHeightWithoutHeader = list.ActualHeight;
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                await ScrollToAsync(1);
                header.Visibility.Should().Be(Visibility.Collapsed, "the viewport must stay unchanged while dragging");
                list.ActualHeight.Should().Be(listHeightWithoutHeader);
                thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
                await ScrollToAsync(1);
                header.Visibility.Should().Be(Visibility.Visible);
                header.DataContext.Should().BeSameAs(firstParent);
                header.ActualHeight.Should().Be(34);
                var topRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                topRow.TranslatePoint(new Point(), repositories).Y.Should().BeGreaterThanOrEqualTo(header.ActualHeight);

                await ScrollToAsync(2);
                header.DataContext.Should().BeSameAs(firstParent);
                list.SelectedItem = secondChild;
                GetComponentInWindow<ToggleButton>(repositories, "StickyFavoriteButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                A.CallTo(() => favorites.SetFavorite(firstParent.RepositoryInfo.SafePath, true)).MustHaveHappenedOnceExactly();

                header.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                {
                    RoutedEvent = UIElement.MouseLeftButtonUpEvent,
                });
                var menu = GetComponentInWindow<ContextMenu>(repositories, "mnuStickyRepositoryContext");
                for (int attempt = 0; !menu.IsOpen && attempt < 100; attempt++)
                {
                    await Task.Delay(20);
                }
                menu.IsOpen.Should().BeTrue();
                menu.Items.Cast<object>().Should().ContainSingle()
                    .Which.Should().BeOfType<AcrylicMenuItem>().Which.Header.Should().Be("Open");
                A.CallTo(() => monitor.RefreshRepositoryAsync(firstParent.Path, A<CancellationToken>._))
                    .MustHaveHappenedOnceExactly();
                scroll.VerticalOffset.Should().Be(2);
                list.SelectedItem.Should().BeSameAs(secondChild);
                repositories.CloseContextMenu();

                var childMenu = GetComponentInWindow<ContextMenu>(repositories, "mnuRepositoryContext");
                (await repositories.OpenContextMenuAsync(childMenu, list, PlacementMode.MousePoint)).Should().BeTrue();
                childMenu.Items.Cast<object>().Should().ContainSingle()
                    .Which.Should().BeOfType<AcrylicMenuItem>().Which.Header.Should().Be("Open");
                repositories.CloseContextMenu();

                await ScrollToAsync(3);
                header.Visibility.Should().Be(Visibility.Collapsed);
                await ScrollToAsync(4);
                header.DataContext.Should().BeSameAs(secondParent);
                header.Visibility.Should().Be(Visibility.Visible);

                double listHeightWithHeader = list.ActualHeight;
                thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                await ScrollToAsync(1);
                header.DataContext.Should().BeSameAs(secondParent, "the header is frozen even when dragging into another family");
                list.ActualHeight.Should().Be(listHeightWithHeader);
                await ScrollToAsync(0);
                header.Visibility.Should().Be(Visibility.Visible, "an existing header stays in place while dragging");
                header.DataContext.Should().BeSameAs(secondParent);
                list.ActualHeight.Should().Be(listHeightWithHeader);
                thumb.RaiseEvent(new DragCompletedEventArgs(0, 0, true) { RoutedEvent = Thumb.DragCompletedEvent });
                await ScrollToAsync(0);
                header.Visibility.Should().Be(Visibility.Collapsed, "a cancelled drag also restores normal header updates");

                model.ItemsSource = Array.Empty<RepositoryViewModel>();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                header.Visibility.Should().Be(Visibility.Collapsed);
                header.DataContext.Should().BeNull();

                async Task ScrollToAsync(int index)
                {
                    scroll.ScrollToVerticalOffset(index);
                    window.UpdateLayout();
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
            }
            finally
            {
                window.Close();
                foreach (var item in items)
                {
                    item.Dispose();
                }
            }

            async IAsyncEnumerable<UserInterfaceRepositoryActionBase> MenuEntries()
            {
                await Task.Yield();
                yield return new UserInterfaceRepositoryAction("Open", firstParent.Repository);
            }
        });
    }

    [WpfTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public Task RepositoryList_ShouldScrollByWholeItemsWithDifferentHeights(string theme)
    {
        return RunOnWpfDispatcherAsync(() =>
        {
            var repositories = new RepositoryList();
            foreach (var resource in new[] { $"Themes/Theme.{theme}.xaml", "Themes/RepositoryStyles.xaml" })
            {
                repositories.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"/RepoM.UI;component/{resource}", UriKind.Relative),
                });
            }

            var list = GetComponentInWindow<ListBox>(repositories, "lstRepositories");
            for (int index = 0; index < 12; index++)
            {
                list.Items.Add(new ListBoxItem
                {
                    Content = new Border(),
                    Height = index % 2 == 0 ? 60 : 110,
                });
            }

            var window = new Window { Content = repositories, Width = 400, Height = 300, };
            try
            {
                window.Show();
                window.UpdateLayout();
                var scroll = FindChild<ScrollViewer>(list);
                scroll.LineDown();
                window.UpdateLayout();

                scroll.VerticalOffset.Should().Be(1);
                var topRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                topRow.TranslatePoint(new Point(), FindChild<ScrollContentPresenter>(list)).Y.Should().BeGreaterThanOrEqualTo(0);

                scroll.ScrollToVerticalOffset(2.5);
                window.UpdateLayout();
                scroll.VerticalOffset.Should().Be(2);
                topRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(2);
                topRow.TranslatePoint(new Point(), FindChild<ScrollContentPresenter>(list)).Y.Should().BeGreaterThanOrEqualTo(0);
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        });
    }

    [WpfTheory]
    [InlineData(false)]
    [InlineData(true)]
    public Task MainWindow_ScanMenu_ShouldObserveAndLogScanFailures(bool clear)
    {
        return RunOnWpfDispatcherAsync(() =>
        {
            using var store = new RepositoryStore();
            var monitor = A.Fake<IRepositoryMonitorService>();
            A.CallTo(() => monitor.IsScanning).Returns(Observable.Return(false));
            var failure = new IOException("Git worktree scan failed");
            A.CallTo(() => monitor.ScanAsync(A<CancellationToken>._)).Returns(Task.FromException(failure));
            var logger = A.Fake<ILogger>();
            var window = new MainWindow(monitor, store,
                A.Fake<IFavoriteService>(), A.Fake<IRepositoryMonitoringService>(), A.Fake<IRepositoryMonitoringEvents>(),
                A.Fake<IRepositoryIgnoreStore>(), A.Fake<IAppSettingsService>(), A.Fake<ITranslationService>(),
                A.Fake<IAppDataPathProvider>(), new MockFileSystem(), new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance),
                CreateOrdering(), A.Fake<IThreadDispatcher>(), CreateFiltering(), A.Fake<IQuickFilterService>(),
                [A.Fake<INamedQueryParser>()], A.Fake<IModuleManager>(), logger,
                A.Fake<IUserMenuActionMenuFactory>(), new ApplicationPresentation(), A.Fake<IRepositoryMatcher>(), new ApplicationUpdate());
            try
            {
                var scanMenu = GetComponentInWindow<MenuItem>(window, "ScanMenuItem");
                var menu = clear ? (MenuItem)((MenuItem)scanMenu.Parent).Items[1] : scanMenu;

                menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                Fake.GetCalls(logger).Should().Contain(call => call.Method.Name == nameof(ILogger.Log)
                    && Equals(call.Arguments[0], LogLevel.Error) && ReferenceEquals(call.Arguments[3], failure));
                A.CallTo(() => monitor.ScanAsync(A<CancellationToken>._)).MustHaveHappenedOnceExactly();
            }
            finally
            {
                window.Shutdown();
            }

            return Task.CompletedTask;
        });
    }

    [WpfFact]
    public Task ContextMenu_ShouldHandleControlWithoutWindowAndMergeWindowResourcesWhenAttached()
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            var repositories = new RepositoryList();
            repositories.Initialize(new RepositoryListViewModel(
                A.Fake<IRepositoryMonitorService>(),
                new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance),
                A.Fake<IUserMenuActionMenuFactory>(),
                NullLogger.Instance,
                A.Fake<ICommand>()));
            var menu = new ContextMenu();
            menu.Items.Add("stale");

            var detachedResult = await repositories.OpenContextMenuAsync(menu, repositories, PlacementMode.MousePoint);

            detachedResult.Should().BeFalse();
            menu.Items.Count.Should().Be(0);
            menu.Resources.MergedDictionaries.Should().BeEmpty();

            var window = new Window { Content = repositories };
            var attachedResult = await repositories.OpenContextMenuAsync(menu, repositories, PlacementMode.MousePoint);
            await repositories.OpenContextMenuAsync(menu, repositories, PlacementMode.MousePoint);

            attachedResult.Should().BeFalse();
            menu.Resources.MergedDictionaries.Should().ContainSingle().Which.Should().BeSameAs(window.Resources);
        });
    }

    [WpfFact]
    public void ApplicationResources_ShouldLoadFromUiAssembly()
    {
        var resources = new ResourceDictionary
        {
            Source = new Uri("/RepoM.UI;component/UIResources.xaml", UriKind.Relative),
        };

        resources[typeof(AcrylicContextMenu)].Should().BeOfType<Style>();
        resources[typeof(AcrylicMenuItem)].Should().BeOfType<Style>();
    }

    [WpfFact]
    public async Task XamlPngComparer_ShouldAllowSmallRenderingNoiseButRejectVisibleChanges()
    {
        byte[] referencePixels = [.. Enumerable.Repeat((byte)128, 100 * 100 * 4),];
        for (int offset = 3; offset < referencePixels.Length; offset += 4)
        {
            referencePixels[offset] = 255;
        }

        byte[] slightlyDifferentPixels = (byte[])referencePixels.Clone();
        slightlyDifferentPixels[0] = 130;
        var reference = CreatePng(100, 100, referencePixels);
        var slightlyDifferent = CreatePng(100, 100, slightlyDifferentPixels);
        (await XamlPngComparer.CompareAsync(slightlyDifferent, reference, new Dictionary<string, object>()))
            .IsEqual.Should().BeTrue();

        byte[] visiblyDifferentPixels = (byte[])referencePixels.Clone();
        for (int offset = 0; offset < visiblyDifferentPixels.Length / 2; offset += 4)
        {
            visiblyDifferentPixels[offset] = 0;
        }

        var visiblyDifferent = CreatePng(100, 100, visiblyDifferentPixels);
        (await XamlPngComparer.CompareAsync(visiblyDifferent, reference, new Dictionary<string, object>()))
            .IsEqual.Should().BeFalse();
    }

    [WpfTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void RepositoryScrollBar_ShouldUseCompactThemeAwareThumb(string theme)
    {
        var scrollbar = new ScrollBar { Orientation = Orientation.Vertical };
        scrollbar.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/RepoM.UI;component/Themes/Theme.{theme}.xaml", UriKind.Relative),
        });
        scrollbar.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/RepoM.UI;component/Themes/RepositoryStyles.xaml", UriKind.Relative),
        });
        scrollbar.Style = (Style)scrollbar.FindResource("RepositoryScrollBar");
        scrollbar.Measure(new System.Windows.Size(12, 100));
        scrollbar.Arrange(new Rect(0, 0, 12, 100));
        scrollbar.UpdateLayout();
        scrollbar.ApplyTemplate();

        scrollbar.Width.Should().Be(8);
        var track = (Track)scrollbar.Template.FindName("PART_Track", scrollbar);
        track.DecreaseRepeatButton.Opacity.Should().Be(0);
        track.IncreaseRepeatButton.Opacity.Should().Be(0);
        var thumb = track.Thumb;
        thumb.ApplyTemplate();
        var surface = (Border)thumb.Template.FindName("thumbSurface", thumb);
        surface.CornerRadius.Should().Be(new CornerRadius(2));
        surface.Margin.Should().Be(new Thickness(2));
        surface.Background.Should().BeSameAs(scrollbar.FindResource("RepositoryScrollBarThumb"));
    }

    [WpfTheory]
    [InlineData("Dark", "\U0001F441", false, false)]
    [InlineData("Dark", "\U0001F441", true, false)]
    [InlineData("Dark", "\U0001F441", true, true)]
    [InlineData("Light", "\U0001F441", false, false)]
    [InlineData("Light", "\U0001F441", true, false)]
    [InlineData("Light", "\U0001F441", true, true)]
    [InlineData("Dark", "\u2605", false, false)]
    [InlineData("Dark", "\u2605", true, false)]
    [InlineData("Dark", "\u2605", true, true)]
    [InlineData("Light", "\u2605", false, false)]
    [InlineData("Light", "\u2605", true, false)]
    [InlineData("Light", "\u2605", true, true)]
    [InlineData("Dark", "services", false, false)]
    [InlineData("Dark", "services", true, false)]
    [InlineData("Dark", "services", true, true)]
    [InlineData("Light", "services", false, false)]
    [InlineData("Light", "services", true, false)]
    [InlineData("Light", "services", true, true)]
    public void QuickFilter_ShouldUseThemeColorsAndPreserveBuiltInSymbols(string theme, string filterLabel, bool active, bool inverse)
    {
        var bar = new QuickFilterBar();
        var items = GetComponentInWindow<ItemsControl>(bar, "quickFilterItemsControl");
        var presenter = new ContentPresenter
        {
            ContentTemplate = items.ItemTemplate,
            Content = new QuickFilterViewModel(new QuickFilterModel
            {
                Label = filterLabel, IsBuiltIn = filterLabel != "services", IsActive = active, IsInverse = inverse,
            }, A.Fake<IQuickFilterService>()),
        };
        presenter.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri($"/RepoM.UI;component/Themes/Theme.{theme}.xaml", UriKind.Relative),
        });
        presenter.Measure(new System.Windows.Size(100, 100));
        presenter.Arrange(new Rect(presenter.DesiredSize));
        presenter.UpdateLayout();

        var border = (Border)items.ItemTemplate.FindName("qfBorder", presenter);
        var symbol = (Grid)items.ItemTemplate.FindName("monitoringSymbol", presenter);
        var label = (TextBlock)items.ItemTemplate.FindName("filterLabel", presenter);
        if (filterLabel == "\U0001F441")
        {
            label.Visibility.Should().Be(Visibility.Collapsed);
            symbol.Visibility.Should().Be(Visibility.Visible);
            border.BorderThickness.Should().Be(new Thickness(2));
            border.BorderBrush.Should().BeSameAs(presenter.FindResource("RepositoryMonitoringBorder"));
            var corner = FindChild<System.Windows.Shapes.Path>(symbol);
            corner.Fill.Should().BeSameAs(presenter.FindResource("RepositoryMonitoringActive"));
            corner.TranslatePoint(new Point(corner.ActualWidth, 0), border)
                .Should().Be(new Point(border.ActualWidth - 2, 2));
            border.ToolTip.Should().Be("Active");
        }
        else
        {
            label.Visibility.Should().Be(Visibility.Visible);
            symbol.Visibility.Should().Be(Visibility.Collapsed);
            border.BorderThickness.Should().Be(new Thickness(1));
            if (active)
            {
                border.BorderBrush.Should().BeSameAs(presenter.FindResource(
                    inverse ? "QuickFilterInverseBorder" : "QuickFilterSelectedBorder"));
            }
            else
            {
                ((SolidColorBrush)border.BorderBrush).Color.A.Should().Be(0);
            }

            var foreground = (filterLabel, active, inverse) switch
            {
                ("\u2605", _, _) => "PreviewFavorite",
                (_, false, _) => "PreviewMutedForeground",
                (_, true, true) => "QuickFilterInverseForeground",
                _ => "PreviewForeground",
            };
            label.Foreground.Should().BeSameAs(presenter.FindResource(foreground));
        }

        var expectedBackground = (active, inverse) switch
        {
            (false, _) => "PreviewTagBackground",
            (true, true) => "QuickFilterInverseBackground",
            _ => "QuickFilterSelectedBackground",
        };
        border.Background.Should().BeSameAs(presenter.FindResource(expectedBackground));
    }

    [WpfTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void FocusingRowButton_ShouldMoveSelectionFromPreviousRepository(bool initiallyExpanded)
    {
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var monitoring = new RepositoryMonitoringStateService();
        using var first = new RepositoryViewModel(CompactRepositoryInfo(0, 0, 0),
            A.Fake<IFavoriteService>(), monitoring, monitoring);
        using var second = new RepositoryViewModel(CompactRepositoryInfo(0, 0, 0),
            A.Fake<IFavoriteService>(), monitoring, monitoring) { IsExpanded = initiallyExpanded };
        var firstComponent = new RepositoryComponent();
        var secondComponent = new RepositoryComponent();
        var firstRow = new ListBoxItem { DataContext = first, Content = firstComponent };
        var secondRow = new ListBoxItem { DataContext = second, Content = secondComponent };
        var list = new ListBox { SelectionMode = SelectionMode.Single };
        foreach (var resource in new[] { "Themes/Theme.Dark.xaml", "Themes/RepositoryStyles.xaml", "i18n/en-us.xaml" })
        {
            list.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/RepoM.UI;component/{resource}", UriKind.Relative),
            });
        }

        list.ItemContainerStyle = (Style)list.FindResource("RepositoryRow");
        list.Items.Add(firstRow);
        list.Items.Add(secondRow);
        var window = new Window { Content = list, Width = 400, Height = 400 };
        Appearance.SetEnableAnimations(window, false);
        try
        {
            window.Show();
            window.UpdateLayout();
            list.SelectedItem = firstRow;
            firstRow.IsSelected.Should().BeTrue();

            var arrow = GetComponentInWindow<Button>(secondComponent, "DisplayModeButton");
            arrow.Focus().Should().BeTrue();
            arrow.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            second.IsExpanded.Should().Be(!initiallyExpanded);
            firstRow.IsKeyboardFocusWithin.Should().BeFalse();
            firstRow.IsSelected.Should().BeFalse();
            secondRow.IsKeyboardFocusWithin.Should().BeTrue();
            list.SelectedItem.Should().BeSameAs(secondRow);
            list.SelectedItems.Count.Should().Be(1);

            var favorite = GetComponentInWindow<ToggleButton>(firstComponent, "FavoriteButton");
            favorite.Focus().Should().BeTrue();
            secondRow.IsSelected.Should().BeFalse();
            secondRow.IsKeyboardFocusWithin.Should().BeFalse();
            list.SelectedItem.Should().BeSameAs(firstRow);
        }
        finally
        {
            window.Close();
        }
    }

    [WpfTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void MonitoringBorder_ShouldFollowStateWithoutReplacingSelectionBackground(string theme)
    {
        var monitoring = new RepositoryMonitoringStateService();
        using var repository = new RepositoryViewModel(CompactRepositoryInfo(0, 0, 0),
            A.Fake<IFavoriteService>(), monitoring, monitoring);
        var component = new RepositoryComponent();
        var row = new ListBoxItem { DataContext = repository, Content = component };
        foreach (var resource in new[] { $"Themes/Theme.{theme}.xaml", "Themes/RepositoryStyles.xaml", })
        {
            row.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/RepoM.UI;component/{resource}", UriKind.Relative),
            });
        }
        row.Style = (Style)row.FindResource("RepositoryRow");
        row.ApplyTemplate();
        row.Measure(new System.Windows.Size(320, double.PositiveInfinity));
        row.Arrange(new Rect(0, 0, 320, row.DesiredSize.Height));
        row.UpdateLayout();
        var card = (Border)row.Template.FindName("card", row);
        var cornerButton = GetComponentInWindow<ToggleButton>(component, "MonitoringButton");
        cornerButton.TranslatePoint(new Point(cornerButton.ActualWidth, 0), card)
            .Should().Be(new Point(card.ActualWidth, 0));
        var corner = (System.Windows.Shapes.Path)cornerButton.Template.FindName("corner", cornerButton);
        corner.Data.FillContains(new Point(13.9, 0.1)).Should().BeFalse("the inner corner must remain rounded");
        corner.Data.FillContains(new Point(11, 4)).Should().BeTrue();
        corner.TranslatePoint(new Point(corner.ActualWidth, 0), card)
            .Should().Be(new Point(card.ActualWidth - card.BorderThickness.Right, card.BorderThickness.Top));
        corner.ActualWidth.Should().Be(14);
        corner.ActualHeight.Should().Be(14);
        ((SolidColorBrush)corner.Fill).Color.A.Should().Be(0);
        corner.IsHitTestVisible.Should().BeTrue();
        ((SolidColorBrush)card.BorderBrush).Color.A.Should().Be(0);
        repository.ToggleMonitoring();
        card.BorderBrush.Should().BeSameAs(row.FindResource("RepositoryMonitoringBorder"));
        corner.Fill.Should().BeSameAs(cornerButton.Foreground);
        ((SolidColorBrush)corner.Fill).Color.Should().Be(((SolidColorBrush)card.BorderBrush).Color);
        card.BorderThickness.Should().Be(new Thickness(2));

        row.IsSelected = true;
        card.Background.Should().BeSameAs(row.FindResource("PreviewSelectedSurface"));
        repository.ToggleMonitoring();
        ((SolidColorBrush)card.BorderBrush).Color.A.Should().Be(0);
        ((SolidColorBrush)corner.Fill).Color.A.Should().Be(0);
        card.Background.Should().BeSameAs(row.FindResource("PreviewSelectedSurface"));
    }

    [WpfTheory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public void CompactRow_ShouldKeepStatusVisibleAtNarrowWidthsAndRefreshInPlace(string theme)
    {
        var monitoring = new RepositoryMonitoringStateService();
        using var repository = new RepositoryViewModel(
            CompactRepositoryInfo(2, 3, 1), A.Fake<IFavoriteService>(),
            monitoring, monitoring)
        {
            IsExpanded = false,
        };
        var component = new RepositoryComponent { DataContext = repository };
        foreach (var resource in new[] { $"Themes/Theme.{theme}.xaml", "Themes/RepositoryStyles.xaml", "i18n/en-us.xaml", })
        {
            component.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/RepoM.UI;component/{resource}", UriKind.Relative),
            });
        }

        void Layout()
        {
            component.Measure(new System.Windows.Size(320, double.PositiveInfinity));
            component.Arrange(new Rect(0, 0, 320, component.DesiredSize.Height));
            component.UpdateLayout();
        }

        Layout();
        var branch = GetComponentInWindow<Run>(component, "CompactBranch");
        var heading = GetComponentInWindow<TextBlock>(component, "CompactHeading");
        var ahead = GetComponentInWindow<TextBlock>(component, "CompactAhead");
        var behind = GetComponentInWindow<TextBlock>(component, "CompactBehind");
        var dirty = GetComponentInWindow<TextBlock>(component, "CompactDirty");
        var indicators = GetComponentInWindow<StackPanel>(component, "CompactStatus");
        var favorite = GetComponentInWindow<ToggleButton>(component, "FavoriteButton");
        var radar = GetComponentInWindow<ToggleButton>(component, "MonitoringButton");
        radar.Visibility.Should().Be(Visibility.Visible);
        radar.IsChecked.Should().BeFalse();
        radar.TranslatePoint(new Point(radar.ActualWidth, 0), component).X.Should()
            .BeApproximately(component.ActualWidth, 0.1);
        radar.TranslatePoint(new Point(), component).Y.Should().BeApproximately(0, 0.1);
        var offColor = ((SolidColorBrush)radar.Foreground).Color;
        radar.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Layout();
        radar.IsChecked.Should().BeTrue();
        ((SolidColorBrush)radar.Foreground).Color.Should().NotBe(offColor);
        branch.Text.Should().Be("   feature/a-very-long-branch-name-that-must-be-truncated");
        heading.ActualWidth.Should().BePositive();
        var name = (Run)heading.Inlines.FirstInline;
        name.NextInline.Should().BeSameAs(branch);
        name.FontSize.Should().Be(17);
        name.FontWeight.Should().Be(FontWeights.SemiBold);
        branch.FontSize.Should().Be(heading.FontSize);
        branch.FontWeight.Should().Be(heading.FontWeight);
        branch.Foreground.Should().Be(heading.Foreground);
        heading.TranslatePoint(new Point(heading.ActualWidth, 0), component).X
            .Should().BeLessThanOrEqualTo(indicators.TranslatePoint(new Point(), component).X);
        ahead.Text.Should().Be("\u21912");
        behind.Text.Should().Be("\u21933");
        dirty.Visibility.Should().Be(Visibility.Visible);
        ((SolidColorBrush)dirty.Foreground).Color.Should().NotBe(((SolidColorBrush)ahead.Foreground).Color);
        indicators.ActualWidth.Should().BeApproximately(indicators.DesiredSize.Width, 0.1);
        var rightEdge = indicators.TranslatePoint(new Point(indicators.ActualWidth, 0), component).X;
        rightEdge.Should().BeLessThanOrEqualTo(favorite.TranslatePoint(new Point(), component).X);
        GetComponentInWindow<StackPanel>(component, "EntryDetails").Visibility.Should().Be(Visibility.Collapsed);
        double compactHeight = component.ActualHeight;

        repository.Update(CompactRepositoryInfo(0, 0, 0));
        Layout();
        ahead.Visibility.Should().Be(Visibility.Collapsed);
        behind.Visibility.Should().Be(Visibility.Collapsed);
        dirty.Visibility.Should().Be(Visibility.Collapsed);
        GetComponentInWindow<TextBlock>(component, "CompactUnknown").Visibility.Should().Be(Visibility.Collapsed);
        GetComponentInWindow<TextBlock>(component, "CompactNoUpstream").Visibility.Should().Be(Visibility.Collapsed);

        RepositoryInfo unknown = CompactRepositoryInfo(0, 0, 0);
        unknown.LocalModified = null;
        repository.Update(unknown);
        Layout();
        GetComponentInWindow<TextBlock>(component, "CompactUnknown").Visibility.Should().Be(Visibility.Visible);
        RepositoryInfo noUpstream = CompactRepositoryInfo(0, 0, 0);
        noUpstream.CurrentBranchHasUpstream = false;
        repository.Update(noUpstream);
        Layout();
        GetComponentInWindow<TextBlock>(component, "CompactNoUpstream").Visibility.Should().Be(Visibility.Visible);

        repository.IsExpanded = true;
        repository.Update(CompactRepositoryInfo(2, 3, 1));
        Layout();
        radar.Visibility.Should().Be(Visibility.Visible);
        radar.IsChecked.Should().BeTrue();
        radar.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        repository.EnableMonitoring();
        Layout();
        radar.IsChecked.Should().BeFalse("automatic menu preparation must respect manual opt-out");
        ((SolidColorBrush)radar.Foreground).Color.Should().Be(offColor);
        indicators.Visibility.Should().Be(Visibility.Visible);
        ahead.Visibility.Should().Be(Visibility.Visible);
        behind.Visibility.Should().Be(Visibility.Visible);
        dirty.Visibility.Should().Be(Visibility.Visible);
        indicators.ActualWidth.Should().BeApproximately(indicators.DesiredSize.Width, 0.1);
        indicators.TranslatePoint(new Point(indicators.ActualWidth, 0), component).X
            .Should().BeLessThanOrEqualTo(favorite.TranslatePoint(new Point(), component).X);
        heading.Visibility.Should().Be(Visibility.Collapsed);
        GetComponentInWindow<StackPanel>(component, "EntryDetails").Visibility.Should().Be(Visibility.Visible);
        component.ActualHeight.Should().BeGreaterThan(compactHeight);

        repository.Update(CompactRepositoryInfo(0, 0, 0));
        Layout();
        ahead.Visibility.Should().Be(Visibility.Collapsed);
        behind.Visibility.Should().Be(Visibility.Collapsed);
        dirty.Visibility.Should().Be(Visibility.Collapsed);
    }

    private static RepositoryInfo CompactRepositoryInfo(int ahead, int behind, int modified) => new()
    {
        Name = "A very long repository name that must be truncated",
        Path = @"C:\Repos\Real", SafePath = "C:/Repos/Real",
        CurrentBranch = "feature/a-very-long-branch-name-that-must-be-truncated",
        CurrentBranchHasUpstream = true, AheadBy = ahead, BehindBy = behind,
        LocalAdded = 0, LocalStaged = 0, LocalRemoved = 0,
        LocalModified = modified, LocalMissing = 0, LocalUntracked = 0,
    };

    private static MemoryStream CreatePng(int width, int height, byte[] pixels)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        return stream;
    }

    [WpfFact]
    public Task MainWindow_WorktreeFamily_ExpandsSeparatelyInBothThemes()
    {
        return RunOnWpfDispatcherAsync(async () =>
        {
            foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
            {
                var settings = A.Fake<IAppSettingsService>();
                A.CallTo(() => settings.EnableWorktrees).Returns(true);
                A.CallTo(() => settings.Theme).Returns(theme);
                var filtering = A.Fake<IRepositoryFilteringManager>();
                A.CallTo(() => filtering.CreateFilterObservable(A<IObservable<string>>._))
                    .ReturnsLazily(call => call.GetArgument<IObservable<string>>(0)!
                        .Select(text => (Func<RepositoryViewModel, bool>)(item =>
                            string.IsNullOrWhiteSpace(text) || item.Name.Contains(text, StringComparison.OrdinalIgnoreCase))));
                using var store = new RepositoryStore();
                var window = new MainWindow(RepositoryListViewModelTests.CreateMonitorService(), store,
                    A.Fake<IFavoriteService>(), A.Fake<IRepositoryMonitoringService>(), A.Fake<IRepositoryMonitoringEvents>(),
                    A.Fake<IRepositoryIgnoreStore>(), settings, A.Fake<ITranslationService>(),
                    A.Fake<IAppDataPathProvider>(), new MockFileSystem(), new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance),
                    CreateOrdering(), A.Fake<IThreadDispatcher>(), filtering, A.Fake<IQuickFilterService>(),
                    [A.Fake<INamedQueryParser>()], A.Fake<IModuleManager>(), NullLogger.Instance,
                    A.Fake<IUserMenuActionMenuFactory>(), new ApplicationPresentation(), A.Fake<IRepositoryMatcher>(), new ApplicationUpdate());
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/RepoM.UI;component/i18n/en-us.xaml", UriKind.Relative),
                });
                try
                {
                    window.SetReady();
                    window.Show();
                    store.AddOrUpdateRange([
                        new RepositoryInfo { Name = "main", Path = @"C:\repos\main", SafePath = "C:/repos/main",
                            WorktreePaths = [@"C:\repos\feature", @"C:\repos\other"] },
                        new RepositoryInfo { Name = "feature", Path = @"C:\repos\feature", SafePath = "C:/repos/feature",
                            WorktreePrimaryPath = @"C:\repos\main", WorktreePaths = [@"C:\repos\feature", @"C:\repos\other"] },
                        new RepositoryInfo { Name = "other", Path = @"C:\repos\other", SafePath = "C:/repos/other",
                            WorktreePrimaryPath = @"C:\repos\main", WorktreePaths = [@"C:\repos\feature", @"C:\repos\other"] },
                    ]);
                    var repositories = GetComponentInWindow<RepositoryList>(window, "repositoryList");
                    var list = GetComponentInWindow<ListBox>(repositories, "lstRepositories");
                    for (int attempt = 0; list.Items.Count != 3 && attempt < 100; attempt++)
                    {
                        await Task.Delay(50);
                        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    list.Items.Count.Should().Be(3);
                    window.UpdateLayout();
                    var parent = (RepositoryViewModel)list.Items[0];
                    var parentRow = list.ItemContainerGenerator.ContainerFromIndex(0).Should().BeOfType<ListBoxItem>().Which;
                    var childRow = list.ItemContainerGenerator.ContainerFromIndex(1).Should().BeOfType<ListBoxItem>().Which;
                    var parentComponent = FindChild<RepositoryComponent>(parentRow);
                    childRow.Margin.Left.Should().Be(28);
                    parentRow.Margin.Left.Should().Be(0);
                    var scrollBar = FindChild<ScrollBar>(list);
                    scrollBar.ActualWidth.Should().Be(8, "the scrollbar width stays reserved when nothing scrolls");
                    FindChild<Thumb>(scrollBar).IsVisible.Should().BeFalse();
                    GetComponentInWindow<Button>(parentComponent, "WorktreesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int attempt = 0; list.Items.Count != 1 && attempt < 100; attempt++)
                    {
                        await Task.Delay(20);
                    }

                    list.Items.Count.Should().Be(1);
                    parent.IsExpanded.Should().BeTrue();
                    parent.AreWorktreesExpanded.Should().BeFalse();

                    GetComponentInWindow<TextBox>(window, "txtFilter").Text = "feature";
                    for (int attempt = 0; list.Items.Count != 2 && attempt < 100; attempt++)
                    {
                        await Task.Delay(50);
                    }

                    list.Items.Count.Should().Be(2);
                    parent.IsContextOnly.Should().BeTrue();
                    var showAll = GetComponentInWindow<ToggleButton>(parentComponent, "ShowAllWorktreesButton");
                    showAll.Visibility.Should().Be(Visibility.Visible);
                    list.SelectedItem = list.Items[1];
                    var menu = GetComponentInWindow<AcrylicContextMenu>(repositories, "mnuRepositoryContext");
                    (await repositories.OpenContextMenuAsync(menu, list, PlacementMode.MousePoint)).Should().BeFalse();
                    menu.Items.Count.Should().Be(0);
                    showAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    for (int attempt = 0; list.Items.Count != 3 && attempt < 100; attempt++)
                    {
                        await Task.Delay(20);
                    }

                    list.Items.Count.Should().Be(3);
                    showAll.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    for (int attempt = 0; list.Items.Count != 2 && attempt < 100; attempt++)
                    {
                        await Task.Delay(20);
                    }

                    list.Items.Count.Should().Be(2);
                    GetComponentInWindow<TextBox>(window, "txtFilter").Text = string.Empty;
                    for (int attempt = 0; list.Items.Count != 1 && attempt < 100; attempt++)
                    {
                        await Task.Delay(50);
                    }

                    list.Items.Count.Should().Be(1);
                    parent.AreWorktreesExpanded.Should().BeFalse();
                    Appearance.SetEnableAnimations(repositories, true);
                    GetComponentInWindow<Button>(parentComponent, "WorktreesButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    for (int attempt = 0; list.Items.Count != 3 && attempt < 100; attempt++)
                    {
                        await Task.Delay(20);
                    }

                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                    var expandedRow = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1);
                    expandedRow.HasAnimatedProperties.Should().BeTrue();
                    Appearance.SetEnableAnimations(repositories, false);
                    expandedRow.HasAnimatedProperties.Should().BeFalse();
                }
                finally
                {
                    window.Shutdown();
                }
            }
        });
    }

    [WpfFact]
    public Task MainWindow_ShouldNotifyOnlyWhenShownAfterBeingHidden()
    {
        return RunOnWpfDispatcherAsync(() =>
        {
            using var store = new RepositoryStore();
            var quickFilters = A.Fake<IQuickFilterService>();
            var window = new MainWindow(RepositoryListViewModelTests.CreateMonitorService(), store,
                A.Fake<IFavoriteService>(), A.Fake<IRepositoryMonitoringService>(), A.Fake<IRepositoryMonitoringEvents>(),
                A.Fake<IRepositoryIgnoreStore>(), A.Fake<IAppSettingsService>(), A.Fake<ITranslationService>(),
                A.Fake<IAppDataPathProvider>(), new MockFileSystem(), new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance),
                CreateOrdering(), A.Fake<IThreadDispatcher>(), CreateFiltering(), quickFilters, [A.Fake<INamedQueryParser>()],
                A.Fake<IModuleManager>(), NullLogger.Instance, A.Fake<IUserMenuActionMenuFactory>(), new ApplicationPresentation(),
                A.Fake<IRepositoryMatcher>(), new ApplicationUpdate());
            int shown = 0;
            window.Shown += (_, _) => shown++;

            try
            {
                window.SetReady();
                window.ShowAndActivate();
                window.ShowAndActivate();
                shown.Should().Be(1);
                window.Close();
                window.ShowAndActivate();
                shown.Should().Be(2);
            }
            finally
            {
                window.Shutdown();
            }

            return Task.CompletedTask;
        });
    }

    [WpfFact]
    public async Task MainWindow_ShouldRenderRealRepositoryCardsAndPersistHamburgerAppearanceChoices()
    {
        await RunOnWpfDispatcherAsync(async () =>
        {
            var files = new MockFileSystem();
            var paths = A.Fake<IAppDataPathProvider>();
            A.CallTo(() => paths.AppDataPath).Returns(@"C:\TestSettings");
            var settings = new FileAppSettingsService(paths, files, NullLogger.Instance)
            {
                Theme = AppTheme.Light,
                EnableAnimations = false,
            };
            using var store = new RepositoryStore();
            var favorites = A.Fake<IFavoriteService>();
            var monitoring = A.Fake<IRepositoryMonitoringService>();
            var quickFilters = A.Fake<IQuickFilterService>();
            A.CallTo(() => quickFilters.FindByQuery(A<IQuery>._)).Returns(null);
            var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
            var window = new MainWindow(RepositoryListViewModelTests.CreateMonitorService(), store, favorites, monitoring,
                A.Fake<IRepositoryMonitoringEvents>(), A.Fake<IRepositoryIgnoreStore>(), settings,
                A.Fake<ITranslationService>(), A.Fake<IAppDataPathProvider>(), new MockFileSystem(),
                new ActionExecutor(new SimpleInjector.Container(), NullLogger.Instance), CreateOrdering(), A.Fake<IThreadDispatcher>(),
                CreateFiltering(), quickFilters, [A.Fake<INamedQueryParser>()], A.Fake<IModuleManager>(),
                NullLogger.Instance, menuFactory, new ApplicationPresentation(), A.Fake<IRepositoryMatcher>(), new ApplicationUpdate());
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/RepoM.UI;component/i18n/en-us.xaml", UriKind.Relative),
            });

            try
            {
                window.SetReady();
                window.Show();
                store.AddOrUpdate(new RepositoryInfo
                {
                    Name = "Real repository",
                    Path = @"C:\Repos\Real",
                    SafePath = "C:/Repos/Real",
                    CurrentBranch = "main",
                    Branches = ["main",],
                    Tags = ["work",],
                    WasFound = true,
                });
                var repositories = GetComponentInWindow<RepositoryList>(window, "repositoryList");
                var list = GetComponentInWindow<ListBox>(repositories, "lstRepositories");
                for (int attempt = 0; list.Items.Count == 0 && attempt < 100; attempt++)
                {
                    await Task.Delay(50);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }

                list.Items.Count.Should().Be(1);
                var repository = (RepositoryViewModel)list.Items[0];
                var row = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);
                var component = FindChild<RepositoryComponent>(row);
                // Consume any prefetch caused by the real mouse position when the window appeared.
                list.SelectedItem = repository;
                await ((RepositoryListViewModel)repositories.DataContext).CreateContextMenuEntriesAsync(CancellationToken.None);
                int menuCallsBeforeHover = Fake.GetCalls(menuFactory).Count(call => call.Method.Name == nameof(IUserMenuActionMenuFactory.CreateMenuAsync));
                ((Border)component.Content).RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = Mouse.MouseEnterEvent });
                await Task.Delay(400);
                Fake.GetCalls(menuFactory).Count(call => call.Method.Name == nameof(IUserMenuActionMenuFactory.CreateMenuAsync))
                    .Should().BeGreaterThan(menuCallsBeforeHover);
                var title = GetComponentInWindow<TextBlock>(component, "EntryName");
                title.Text.Should().Be("Real repository");
                var card = (Border)row.Template.FindName("card", row);
                ((SolidColorBrush)card.Background).Color.R.Should().BeGreaterThan(200);
                list.SelectedItem = repository;

                var button = GetComponentInWindow<Button>(component, "DisplayModeButton");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                repository.IsExpanded.Should().BeFalse();
                component.HasAnimatedProperties.Should().BeFalse();
                GetComponentInWindow<StackPanel>(component, "EntryDetails").Visibility.Should().Be(Visibility.Collapsed);
                double titleLeft = GetComponentInWindow<TextBlock>(component, "CompactHeading").TranslatePoint(new Point(), row).X;
                double minimalHeight = component.ActualHeight;

                var animations = GetComponentInWindow<MenuItem>(window, "AnimationsMenuItem");
                animations.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                Appearance.GetEnableAnimations(component).Should().BeTrue();
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                component.HasAnimatedProperties.Should().BeTrue();
                title.TranslatePoint(new Point(), row).X.Should().Be(titleLeft);
                for (int attempt = 0; component.HasAnimatedProperties && attempt < 100; attempt++)
                {
                    await Task.Delay(50);
                }

                window.UpdateLayout();
                component.ActualHeight.Should().BeGreaterThan(minimalHeight);
                component.HasAnimatedProperties.Should().BeFalse();
                list.SelectedItem.Should().BeSameAs(repository);

                GetComponentInWindow<ToggleButton>(component, "FavoriteButton").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                A.CallTo(() => favorites.SetFavorite("C:/Repos/Real", true)).MustHaveHappenedOnceExactly();
                var monitoringButton = GetComponentInWindow<ToggleButton>(component, "MonitoringButton");
                Keyboard.Focus(button);
                var previousFocus = Keyboard.FocusedElement;
                Keyboard.Focus(monitoringButton);
                monitoringButton.IsKeyboardFocused.Should().BeFalse();
                Keyboard.FocusedElement.Should().BeSameAs(previousFocus);
                monitoringButton.IsTabStop.Should().BeFalse();
                var monitoringCorner = (System.Windows.Shapes.Path)monitoringButton.Template.FindName("corner", monitoringButton);
                monitoringCorner.Stroke.Should().BeNull("focus must not draw an outline around the triangle");
                var tags = GetComponentInWindow<ItemsControl>(component, "Tags");
                var tag = FindChild<Button>(tags.ItemContainerGenerator.ContainerFromIndex(0));
                ((IInvokeProvider)new ButtonAutomationPeer(tag).GetPattern(PatternInterface.Invoke)).Invoke();
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                A.CallTo(() => quickFilters.Add("work", A<IQuery>._)).MustHaveHappenedOnceExactly();

                var hamburger = GetComponentInWindow<Button>(window, "MenuButton");
                hamburger.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var menu = GetComponentInWindow<ContextMenu>(window, "SettingsMenu");
                menu.IsOpen.Should().BeTrue();
                var appearance = GetComponentInWindow<MenuItem>(window, "AppearanceMenuItem");
                appearance.IsSubmenuOpen = true;
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var dark = GetComponentInWindow<MenuItem>(window, "ThemeDarkMenuItem");
                dark.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                menu.IsOpen.Should().BeFalse();
                ((SolidColorBrush)window.Background).Color.R.Should().BeLessThan(100);
                GetComponentInWindow<MenuItem>(window, "ThemeLightMenuItem").IsChecked.Should().BeFalse();
                dark.SetCurrentValue(MenuItem.IsCheckedProperty, false);
                dark.IsChecked.Should().BeTrue();
                var system = GetComponentInWindow<MenuItem>(window, "ThemeSystemMenuItem");
                system.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                system.IsChecked.Should().BeTrue();
                dark.IsChecked.Should().BeFalse();
                animations.SetCurrentValue(MenuItem.IsCheckedProperty, false);
                Appearance.GetEnableAnimations(component).Should().BeFalse();

                store.AddOrUpdateRange([
                    new RepositoryInfo { Name = "Real repository", Path = repository.Path, SafePath = "C:/Repos/Real",
                        WorktreePaths = [@"C:\Repos\feature",] },
                    new RepositoryInfo { Name = "feature", Path = @"C:\Repos\feature", SafePath = "C:/Repos/feature",
                        WorktreePrimaryPath = repository.Path, },
                ]);
                var worktrees = GetComponentInWindow<MenuItem>(window, "WorktreesMenuItem");
                worktrees.IsChecked.Should().BeFalse();
                worktrees.SetCurrentValue(MenuItem.IsCheckedProperty, true);
                for (int attempt = 0; list.Items.Count != 2 && attempt < 100; attempt++)
                {
                    await Task.Delay(50);
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                }
                list.Items.Count.Should().Be(2);
                list.Items[0].Should().BeSameAs(repository);
                new FileAppSettingsService(paths, files, NullLogger.Instance).EnableWorktrees.Should().BeTrue();
                worktrees.SetCurrentValue(MenuItem.IsCheckedProperty, false);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                list.Items.Count.Should().Be(1);

                var reloaded = new FileAppSettingsService(paths, files, NullLogger.Instance);
                reloaded.EnableWorktrees.Should().BeFalse();
                reloaded.Theme.Should().Be(AppTheme.System);
                reloaded.EnableAnimations.Should().BeFalse();
                list.SelectedItem.Should().BeSameAs(repository);
            }
            finally
            {
                window.Shutdown();
            }
        });
    }

    private static T GetComponentInWindow<T>(Control control, string name)
    {
        var result = control.FindName(name);
        if (result is T t)
        {
            return t;
        }

        throw new Exception($"Component of type {typeof(T).Name} not found with name {name}");
    }

    private static T FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (TryFindChild<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        throw new InvalidOperationException($"No {typeof(T).Name} found.");
    }

    private static T? TryFindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (TryFindChild<T>(child) is { } descendant)
            {
                return descendant;
            }
        }

        return null;
    }

    private static IRepositoryComparerManager CreateOrdering()
    {
        var manager = A.Fake<IRepositoryComparerManager>();
        A.CallTo(() => manager.SortObservable).Returns(Observable.Return(
            Comparer<RepositoryViewModel>.Create((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name))));
        return manager;
    }

    private static IRepositoryFilteringManager CreateFiltering()
    {
        var manager = A.Fake<IRepositoryFilteringManager>();
        A.CallTo(() => manager.CreateFilterObservable(A<IObservable<string>>._))
            .Returns(Observable.Return<Func<RepositoryViewModel, bool>>(_ => true));
        return manager;
    }
}
