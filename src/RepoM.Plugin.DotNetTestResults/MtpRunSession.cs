namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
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
    private readonly IThreadDispatcher _dispatcher;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _monitor;
    private readonly Lock _gate = new();
    private ProcessActionResult _output;
    private IReadOnlyList<MtpTestResult> _tests = [];
    private bool _dirty;
    private bool _finished;
    private MtpTestRunnerWindow? _live;
    private DispatcherTimer? _refresh;

    public MtpRunSession(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options,
        MtpTestVisualizer visualizer, IThreadDispatcher dispatcher, ILogger logger)
    {
        _visualizer = visualizer;
        _options = options;
        _dispatcher = dispatcher;
        _logger = logger;
        _output = new ProcessActionResult(actionName, startInfo.WorkingDirectory, null, "", "", false, null);
        _directory = Directory.CreateTempSubdirectory("repom-mtp-");
        _eventsDirectory = _directory.CreateSubdirectory("events").FullName;
        _trxDirectory = Path.Combine(_directory.FullName, "trx");
        startInfo.Environment[TestEvent.DIRECTORY_VARIABLE] = _eventsDirectory;
        startInfo.Arguments = startInfo.Arguments.Replace(RESULTS_PLACEHOLDER, _trxDirectory, StringComparison.Ordinal);
        bool live = options.ShowOnSuccess && options.ShowOnFailure;
        if (live)
        {
            dispatcher.Invoke(OpenLiveWindow);
        }

        _monitor = live ? MonitorAsync(actionName, _stop.Token) : Task.CompletedTask;
    }

    public void UpdateOutput(string text, bool isStandardError, bool truncated)
    {
        lock (_gate)
        {
            if (_finished)
            {
                return;
            }

            _output = isStandardError
                ? _output with { StandardError = text, OutputTruncated = _output.OutputTruncated || truncated, }
                : _output with { StandardOutput = text, OutputTruncated = _output.OutputTruncated || truncated, };
            _dirty = true;
        }
    }

    public void Show(ProcessActionResult result)
        => Show(result, MtpTestVisualizer.Summarize(result.StandardOutput));

    internal void Show(ProcessActionResult result, MtpTestSummary? summary)
    {
        StopMonitoring();
        var trx = Directory.Exists(_trxDirectory) ? MtpTestResults.ReadTrx(_trxDirectory, _logger) : [];
        var tests = trx.Count > 0 ? trx : MtpTestResults.ReadReporter(_eventsDirectory, _logger, finished: true);
        bool reused = false;
        if (_live is not null)
        {
            _dispatcher.Invoke(() =>
            {
                _refresh?.Stop();
                if (!_live.IsClosed)
                {
                    _live.Complete(new MtpRunSnapshot(result, tests, summary, Running: false));
                    reused = true;
                }
            });
        }

        // Closing the live window does not cancel the run; the final result still appears.
        if (!reused)
        {
            _visualizer.Show(result, _options, tests, summary);
        }
    }

    private void OpenLiveWindow()
    {
        var window = _visualizer.CreateWindow(_output.ActionName, _options);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200), };
        refresh.Tick += (_, _) =>
        {
            MtpRunSnapshot snapshot;
            lock (_gate)
            {
                if (!_dirty || _finished)
                {
                    return;
                }

                _dirty = false;
                snapshot = new MtpRunSnapshot(_output, _tests, null, Running: true);
            }

            window.Update(snapshot);
        };
        window.Window.Closed += (_, _) => refresh.Stop();
        window.Update(new MtpRunSnapshot(_output, [], null, Running: true));
        window.Show();
        refresh.Start();
        _refresh = refresh;
        _live = window;
    }

    private async Task MonitorAsync(string actionName, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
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
                if (tests.Count == 0)
                {
                    continue;
                }

                lock (_gate)
                {
                    _tests = tests;
                    _dirty = true;
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopping the monitor cancels the timer wait as part of normal shutdown.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            _logger.LogWarning(e, "Live test updates stopped for {Action}.", actionName);
        }
    }

    private void StopMonitoring()
    {
        lock (_gate)
        {
            _finished = true;
        }

        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        _monitor.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        try
        {
            bool shown = _stop.IsCancellationRequested;
            StopMonitoring();
            if (!shown && _live is not null)
            {
                // The run ended without a result; do not leave a window with a running indicator behind.
                _dispatcher.Invoke(() =>
                {
                    _refresh?.Stop();
                    _live.Close();
                });
            }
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
