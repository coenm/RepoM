namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using RepoM.MtpReporter;

internal sealed record MtpTestResult(string Name, string State, string? Details)
{
    public string? Id { get; init; }

    public string? Module { get; init; }

    public string? DisplayName { get; init; }

    public string? Namespace { get; init; }

    public string? TypeName { get; init; }

    public string? MethodName { get; init; }

    public TimeSpan? Duration { get; init; }

    public string? Message { get; init; }

    public string? StackTrace { get; init; }

    public string? Output { get; init; }
}

internal static class MtpTestResults
{
    private const int MAX_FILE_SIZE = 16 * 1024 * 1024;
    
    
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S5332", Justification = "Standard TRX XML namespace identifier; no HTTP request is made. HTTPS would identify a different namespace.")]
    private static readonly XNamespace _trx = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";

    public static IReadOnlyList<MtpTestResult> ReadReporter(string directory, ILogger logger, bool finished)
    {
        var results = new List<MtpTestResult>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.jsonl"))
        {
            try
            {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > MAX_FILE_SIZE)
                {
                    if (finished)
                    {
                        logger.LogWarning("RepoM test event file exceeded the size limit: {File}", path);
                    }

                    continue;
                }

                using var reader = new StreamReader(stream);
                results.AddRange(ReadReporterResults(reader, path, logger, finished));
            }
            catch (IOException e)
            {
                logger.LogWarning(e, "Could not read RepoM test events from {File}.", path);
            }
        }

        return results;
    }

    public static IReadOnlyList<MtpTestResult> ReadTrx(string directory, ILogger logger)
    {
        var results = new List<MtpTestResult>();
        var paths = Directory.EnumerateFiles(directory, "*.trx", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        }).ToArray();
        
        var merged = paths.Where(path => string.Equals(Path.GetDirectoryName(path), Path.Combine(directory, "merged"), StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var path in merged.Length > 0 ? merged : paths)
        {
            try
            {
                using var reader = XmlReader.Create(path, new XmlReaderSettings { MaxCharactersInDocument = MAX_FILE_SIZE, });
                var run = XDocument.Load(reader).Root;
                if (run?.Name != _trx + "TestRun")
                {
                    logger.LogWarning("Unrecognized TRX document: {File}", path);
                    continue;
                }

                results.AddRange(ReadTrxResults(run));
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "Could not read TRX report {File}.", path);
            }
        }

        return results;
    }

    private static Dictionary<string, MtpTestResult>.ValueCollection ReadReporterResults(StreamReader reader, string path, ILogger logger, bool finished)
    {
        var tests = new Dictionary<string, MtpTestResult>(StringComparer.Ordinal);
        while (reader.ReadLine() is { } line)
        {
            try
            {
                var update = JsonSerializer.Deserialize<TestEvent>(line);
                if (update is { Version: TestEvent.SCHEMA_VERSION, Id.Length: > 0, Name.Length: > 0, State.Length: > 0, })
                {
                    tests[update.Id] = new MtpTestResult(update.Name, update.State, update.Details)
                    {
                        Id = update.Id,
                        Module = update.Module,
                        DisplayName = update.DisplayName,
                        Namespace = update.Namespace,
                        TypeName = update.TypeName,
                        MethodName = update.MethodName,
                        Duration = update.DurationMs is { } ms and >= 0 ? TimeSpan.FromMilliseconds(ms) : null,
                        Message = update.Message,
                        StackTrace = update.StackTrace,
                        Output = JoinOutput(update.StandardOutput, update.StandardError),
                    };
                }
            }
            catch (JsonException e)
            {
                if (finished)
                {
                    logger.LogWarning(e, "Invalid RepoM test event in {File}.", path);
                }
            }
        }

        return tests.Values;
    }

    private static IEnumerable<MtpTestResult> ReadTrxResults(XElement run)
    {
        var definitions = (run.Element(_trx + "TestDefinitions")?.Elements(_trx + "UnitTest") ?? [])
            .Select(test => (Id: (string?)test.Attribute("id"), Test: test))
            .Where(test => !string.IsNullOrEmpty(test.Id))
            .DistinctBy(test => test.Id, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(test => test.Id!, test => test.Test, StringComparer.OrdinalIgnoreCase);
        var entries = run.Element(_trx + "Results")?.Descendants(_trx + "UnitTestResult") ?? [];
        foreach (var entry in entries.Where(entry => entry.Element(_trx + "InnerResults") is null))
        {
            var name = (string?)entry.Attribute("testName");
            var outcome = (string?)entry.Attribute("outcome");
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(outcome))
            {
                var testId = (string?)entry.Attribute("testId");
                yield return ReadTrxResult(entry, name, outcome, testId is null ? null : definitions.GetValueOrDefault(testId));
            }
        }
    }

    private static MtpTestResult ReadTrxResult(XElement entry, string name, string outcome, XElement? definition)
    {
        var output = entry.Element(_trx + "Output");
        var error = output?.Element(_trx + "ErrorInfo");
        var message = (string?)error?.Element(_trx + "Message");
        var stackTrace = (string?)error?.Element(_trx + "StackTrace");
        var duration = (string?)entry.Attribute("duration");
        var details = string.Join(Environment.NewLine,
            new[] { duration, message, stackTrace, }.Where(part => !string.IsNullOrWhiteSpace(part)));

        var method = definition?.Element(_trx + "TestMethod");
        var className = (string?)method?.Attribute("className");
        int split = className?.LastIndexOf('.') ?? -1;
        var storage = (string?)definition?.Attribute("storage");

        return new MtpTestResult(name, outcome == "NotExecuted" ? "Skipped" : outcome, details)
        {
            Id = (string?)entry.Attribute("executionId") ?? (string?)entry.Attribute("testId"),
            Module = string.IsNullOrWhiteSpace(storage) ? null : Path.GetFileNameWithoutExtension(storage),
            DisplayName = name,
            Namespace = split > 0 ? className![..split] : null,
            TypeName = string.IsNullOrWhiteSpace(className) ? null : className[(split + 1)..],
            MethodName = (string?)method?.Attribute("name"),
            Duration = TimeSpan.TryParse(duration, CultureInfo.InvariantCulture, out var elapsed) ? elapsed : null,
            Message = message,
            StackTrace = stackTrace,
            Output = JoinOutput((string?)output?.Element(_trx + "StdOut"), (string?)output?.Element(_trx + "StdErr")),
        };
    }

    private static string? JoinOutput(string? standardOutput, string? standardError)
    {
        var text = string.Join(Environment.NewLine, new[] { standardOutput, standardError, }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return text.Length == 0 ? null : text;
    }
}
