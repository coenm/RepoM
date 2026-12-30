namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.MtpReporter;
using RepoM.UI.RepositoryActions;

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
    private readonly ConsoleProcessActionSession _console;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _monitor;

    public MtpRunSession(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options,
        MtpTestVisualizer visualizer, ConsoleProcessActionSession console, ITranslationService translations, ILogger logger)
    {
        _visualizer = visualizer;
        _options = options;
        _translations = translations;
        _logger = logger;
        _console = console;
        _directory = Directory.CreateTempSubdirectory("repom-mtp-");
        _eventsDirectory = _directory.CreateSubdirectory("events").FullName;
        _trxDirectory = Path.Combine(_directory.FullName, "trx");
        startInfo.Environment[TestEvent.DIRECTORY_VARIABLE] = _eventsDirectory;
        startInfo.Arguments = startInfo.Arguments.Replace(RESULTS_PLACEHOLDER, _trxDirectory, StringComparison.Ordinal);
        _monitor = options.ShowOnSuccess && options.ShowOnFailure
            ? MonitorAsync(actionName, _stop.Token)
            : Task.CompletedTask;
    }

    public void UpdateOutput(string text, bool isStandardError, bool truncated)
        => _console.UpdateOutput(text, isStandardError, truncated);

    public void Show(ProcessActionResult result)
        => Show(result, MtpTestVisualizer.Summarize(result.StandardOutput));

    internal void Show(ProcessActionResult result, MtpTestSummary? summary)
    {
        StopMonitoring();
        var trx = Directory.Exists(_trxDirectory) ? MtpTestResults.ReadTrx(_trxDirectory, _logger) : [];
        var tests = trx.Count > 0 ? trx : MtpTestResults.ReadReporter(_eventsDirectory, _logger, finished: true);
        _visualizer.Show(result, _options, tests, summary);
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
                int completed = tests.Count(test => test.State is not ("Discovered" or "Running"));
                _console.UpdateProgress(
                    _translations.Translate("MtpTestsCompleted", completed),
                    tests
                        .TakeLast(100)
                        .Select(test => $"{test.State}  |  {test.Name}")
                        .ToArray());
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
        if (_stop.IsCancellationRequested)
        {
            return;
        }

        _stop.Cancel();
        _monitor.GetAwaiter().GetResult();
        _console.Dispose();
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
