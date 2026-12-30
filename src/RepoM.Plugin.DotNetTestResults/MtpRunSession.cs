namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.Logging;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.MtpReporter;

internal sealed class MtpRunSession : IProcessActionVisualizationSession
{
    private const string RESULTS_PLACEHOLDER = "{repom-results}";
    private readonly DirectoryInfo _directory;
    private readonly string _eventsDirectory;
    private readonly string _trxDirectory;
    private readonly MtpTestVisualizer _visualizer;
    private readonly ProcessVisualizationOptions _options;
    private readonly ITranslationService _translations;
    private readonly ILogger _logger;
    private readonly IThreadDispatcher _dispatcher;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _monitor;
    private Window? _window;
    private TextBlock? _status;
    private ListBox? _list;
    private bool _closed;

    public MtpRunSession(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options,
        MtpTestVisualizer visualizer, IThreadDispatcher dispatcher, ITranslationService translations, ILogger logger)
    {
        _visualizer = visualizer;
        _options = options;
        _translations = translations;
        _logger = logger;
        _dispatcher = dispatcher;
        _directory = Directory.CreateTempSubdirectory("repom-mtp-");
        _eventsDirectory = _directory.CreateSubdirectory("events").FullName;
        _trxDirectory = Path.Combine(_directory.FullName, "trx");
        startInfo.Environment[TestEvent.DIRECTORY_VARIABLE] = _eventsDirectory;
        startInfo.Arguments = startInfo.Arguments.Replace(RESULTS_PLACEHOLDER, _trxDirectory, StringComparison.Ordinal);
        _monitor = options.ShowOnSuccess && options.ShowOnFailure
            ? MonitorAsync(actionName, _stop.Token)
            : Task.CompletedTask;
    }

    public void Show(ProcessActionResult result)
    {
        StopMonitoring();
        var trx = Directory.Exists(_trxDirectory) ? MtpTestResults.ReadTrx(_trxDirectory, _logger) : [];
        var tests = trx.Count > 0 ? trx : MtpTestResults.ReadReporter(_eventsDirectory, _logger, finished: true);
        _visualizer.Show(result, _options, tests);
    }

    private async Task MonitorAsync(string actionName, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        IReadOnlyList<MtpTestResult> previous = [];
        long previousLength = -1;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                long length = new DirectoryInfo(_eventsDirectory).EnumerateFiles("*.jsonl").Sum(file => file.Length);
                if (length == previousLength)
                {
                    continue;
                }

                previousLength = length;
                var tests = MtpTestResults.ReadReporter(_eventsDirectory, _logger, finished: false);
                if (tests.Count == 0 || tests.SequenceEqual(previous))
                {
                    continue;
                }

                previous = tests;
                await Application.Current.Dispatcher.InvokeAsync(
                    () => UpdateWindow(actionName, tests), System.Windows.Threading.DispatcherPriority.Background, cancellationToken).Task.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _logger.LogWarning(e, "Live test updates stopped for {Action}.", actionName);
        }
    }

    private void UpdateWindow(string actionName, IReadOnlyList<MtpTestResult> tests)
    {
        if (_closed)
        {
            return;
        }

        if (_window is null)
        {
            _status = new TextBlock { Margin = new Thickness(0, 0, 0, 5), };
            var progress = new ProgressBar { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 6), };
            _list = new ListBox();
            var content = new DockPanel { Margin = new Thickness(12), };
            DockPanel.SetDock(_status, Dock.Top);
            DockPanel.SetDock(progress, Dock.Top);
            content.Children.Add(_status);
            content.Children.Add(progress);
            content.Children.Add(_list);
            var area = SystemParameters.WorkArea;
            var main = Application.Current.MainWindow;
            double width = Math.Min(area.Width, 520);
            double height = Math.Min(area.Height, 260);
            _window = new Window
            {
                Title = actionName,
                Width = width,
                Height = height,
                ShowActivated = false,
                ShowInTaskbar = false,
                Opacity = _options.Opacity,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = Math.Max(area.Left, area.Right - width - 12),
                Top = Math.Max(area.Top, area.Bottom - height - 12),
                Background = main?.TryFindResource("PreviewBackground") as System.Windows.Media.Brush ?? SystemColors.WindowBrush,
                Foreground = main?.TryFindResource("PreviewForeground") as System.Windows.Media.Brush ?? SystemColors.WindowTextBrush,
                Content = content,
            };
            _window.Closed += (_, _) => _closed = true;
            _window.Show();
        }

        int completed = tests.Count(test => test.State is not ("Discovered" or "Running"));
        _status!.Text = _translations.Translate("MtpTestsCompleted", completed);
        _list!.ItemsSource = tests.TakeLast(100).Select(test => $"{test.State}  |  {test.Name}").ToArray();
    }

    private void StopMonitoring()
    {
        if (!_stop.IsCancellationRequested)
        {
            _stop.Cancel();
            _monitor.GetAwaiter().GetResult();
            if (_window is not null)
            {
                _dispatcher.Invoke(() =>
                {
                    if (!_closed)
                    {
                        _window.Close();
                    }
                });
            }
        }
    }

    public void Dispose()
    {
        try
        {
            StopMonitoring();
        }
        finally
        {
            _stop.Dispose();
            try
            {
                _directory.Delete(recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(e, "Could not remove temporary test artifacts in {Directory}.", _directory.FullName);
            }
        }
    }
}
