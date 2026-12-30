namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using RepoM.MtpReporter;

internal sealed record MtpTestResult(string Name, string State, string? Details);

internal static class MtpTestResults
{
    private const int MAX_FILE_SIZE = 16 * 1024 * 1024;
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
                var tests = new Dictionary<string, MtpTestResult>(StringComparer.Ordinal);
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    try
                    {
                        var update = JsonSerializer.Deserialize<TestEvent>(line);
                        if (update is { Version: TestEvent.SCHEMA_VERSION, Id.Length: > 0, Name.Length: > 0, State.Length: > 0, })
                        {
                            tests[update.Id] = new MtpTestResult(update.Name, update.State, update.Details);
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

                results.AddRange(tests.Values);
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

                var entries = run.Element(_trx + "Results")?.Descendants(_trx + "UnitTestResult") ?? [];
                foreach (var entry in entries.Where(entry => entry.Element(_trx + "InnerResults") is null))
                {
                    var name = (string?)entry.Attribute("testName");
                    var outcome = (string?)entry.Attribute("outcome");
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(outcome))
                    {
                        continue;
                    }

                    var error = entry.Element(_trx + "Output")?.Element(_trx + "ErrorInfo");
                    var details = string.Join(Environment.NewLine,
                        new[] { (string?)entry.Attribute("duration"), (string?)error?.Element(_trx + "Message"), (string?)error?.Element(_trx + "StackTrace"), }
                            .Where(part => !string.IsNullOrWhiteSpace(part)));
                    results.Add(new MtpTestResult(name, outcome == "NotExecuted" ? "Skipped" : outcome, details));
                }
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(e, "Could not read TRX report {File}.", path);
            }
        }

        return results;
    }
}
