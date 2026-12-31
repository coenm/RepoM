namespace RepoM.Plugin.DotNetTestResults;

using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;

internal sealed partial class MtpTestVisualizer(ITranslationService translations, IThreadDispatcher dispatcher, ILogger logger)
    : IProcessActionSessionVisualizer
{
    public string Name => "dotnet-test-viewer";

    public void Show(ProcessActionResult result, ProcessVisualizationOptions options)
        => Show(result, options, []);

    public IProcessActionVisualizationSession Prepare(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options)
        => CreateSession(startInfo, actionName, options);

    internal MtpRunSession CreateSession(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options)
        => new(startInfo, actionName, options, this, dispatcher, logger);

    internal void Show(ProcessActionResult result, ProcessVisualizationOptions options, IReadOnlyList<MtpTestResult> tests)
        => Show(result, options, tests, Summarize(result.StandardOutput));

    internal void Show(ProcessActionResult result, ProcessVisualizationOptions options, IReadOnlyList<MtpTestResult> tests, MtpTestSummary? summary)
        => dispatcher.Invoke(() =>
        {
            var window = CreateWindow(result.ActionName, options);
            window.Complete(new MtpRunSnapshot(result, tests, summary, Running: false));
            window.Show();
        });

    /// <summary>Creates the runner window; must be called on the UI thread.</summary>
    internal MtpTestRunnerWindow CreateWindow(string actionName, ProcessVisualizationOptions options)
        => new(actionName, options, translations);

    internal static MtpTestSummary? Summarize(string output)
    {
        var text = AnsiSequence().Replace(output, string.Empty).ReplaceLineEndings("\n");
        var headings = SummaryHeading().Matches(text);
        if (headings.Count == 0)
        {
            return null;
        }

        var heading = headings[^1];
        var summary = SummaryCounters().Match(text, heading.Index + heading.Length);
        if (!summary.Success
            || !int.TryParse(summary.Groups["total"].ValueSpan, out int total)
            || !int.TryParse(summary.Groups["passed"].ValueSpan, out int passed)
            || !int.TryParse(summary.Groups["failed"].ValueSpan, out int failed)
            || !int.TryParse(summary.Groups["skipped"].ValueSpan, out int skipped)
            || (long)passed + failed + skipped != total)
        {
            return null;
        }

        var errors = summary.Groups["errors"];
        int runErrors = 0;
        if (errors.Success && !int.TryParse(errors.ValueSpan, out runErrors))
        {
            return null;
        }

        return new MtpTestSummary(total, passed, failed, skipped, runErrors, summary.Groups["duration"].Value.Trim());
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiSequence();

    [GeneratedRegex(@"^Test run summary:[^\n]*\n", RegexOptions.Multiline)]
    private static partial Regex SummaryHeading();

    [GeneratedRegex(@"\G(?:[ \t]+error:[ \t]*(?<errors>[0-9]+)[ \t]*\n)?(?:[ \t]*\n)*[ \t]+total:[ \t]*(?<total>[0-9]+)[ \t]*\n[ \t]+failed:[ \t]*(?<failed>[0-9]+)[ \t]*\n[ \t]+succeeded:[ \t]*(?<passed>[0-9]+)[ \t]*\n[ \t]+skipped:[ \t]*(?<skipped>[0-9]+)[ \t]*\n[ \t]+duration:[ \t]*(?<duration>[^\n]+)")]
    private static partial Regex SummaryCounters();
}

internal sealed record MtpTestSummary(int Total, int Passed, int Failed, int Skipped, int RunErrors, string Duration);
