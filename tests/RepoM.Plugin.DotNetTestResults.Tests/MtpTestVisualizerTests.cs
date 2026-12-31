namespace RepoM.Plugin.DotNetTestResults.Tests;

using AwesomeAssertions;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.MtpReporter;
using Xunit;

public class MtpTestVisualizerTests
{
    [Fact]
    public void Summarize_UsesFinalMtpCountersAndIgnoresAnsiColor()
    {
        var output = """
            Test run summary: Passed! - first.dll
              total: 1
              failed: 0
              succeeded: 1
              skipped: 0
              duration: 1ms
            Test run summary: {color}Failed!{reset}
              total: 12
              failed: 2
              succeeded: 9
              skipped: 1
              duration: 2s 32ms
            """.Replace("{color}", "\u001b[31m").Replace("{reset}", "\u001b[0m").ReplaceLineEndings("\r\n");

        MtpTestVisualizer.Summarize(output).Should().Be(new MtpTestSummary(12, 9, 2, 1, 0, "2s 32ms"));
    }

    [Fact]
    public void Summarize_ShowsRunnerErrorsSeparatelyFromTestFailures()
    {
        const string OUTPUT = """
            Test run summary: Zero tests ran
              error: 1

              total: 0
              failed: 0
              succeeded: 0
              skipped: 0
              duration: 649ms
            Test run completed with non-success exit code: 8
            """;

        MtpTestVisualizer.Summarize(OUTPUT).Should().Be(new MtpTestSummary(0, 0, 0, 0, 1, "649ms"));
    }

    [Theory]
    [InlineData("Failed to restore project")]
    [InlineData("Test run summary: Failed!\n  error: 1")]
    [InlineData("Test run summary: Failed!\n  total: 4\n  failed: 1\n  succeeded: 1\n  skipped: 1\n  duration: 1s")]
    public void Summarize_DoesNotInventCountsForUnrecognizedOutput(string output)
    {
        MtpTestVisualizer.Summarize(output).Should().BeNull();
    }

    [Theory]
    [InlineData("2147483648", "0", "0", "0", "0")]
    [InlineData("0", "2147483648", "0", "0", "0")]
    [InlineData("0", "0", "2147483648", "0", "0")]
    [InlineData("0", "0", "0", "2147483648", "0")]
    [InlineData("0", "0", "0", "0", "2147483648")]
    public void Summarize_RejectsCountersOutsideTheSupportedRange(string total, string failed, string passed, string skipped, string errors)
    {
        var output = $"""
            Test run summary: Failed!
              error: {errors}
              total: {total}
              failed: {failed}
              succeeded: {passed}
              skipped: {skipped}
              duration: 1s
            """;

        MtpTestVisualizer.Summarize(output).Should().BeNull();
    }

    [Fact]
    public void Reporter_UsesLatestStateWithoutMergingTestsFromDifferentModules()
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-tests-");
        try
        {
            File.WriteAllLines(Path.Combine(directory.FullName, "a.jsonl"),
            [
                JsonSerializer.Serialize(new TestEvent(1, "1", "ModuleA / Test", "Discovered", null)),
                JsonSerializer.Serialize(new TestEvent(1, "1", "ModuleA / Test", "Failed", "Assertion failed")),
                """{"Version":1,"Id":""",
            ]);
            File.WriteAllLines(Path.Combine(directory.FullName, "b.jsonl"),
            [
                JsonSerializer.Serialize(new TestEvent(1, "1", "ModuleB / Test", "Passed", null)),
            ]);

            MtpTestResults.ReadReporter(directory.FullName, NullLogger.Instance, finished: false).Should().BeEquivalentTo(new[]
            {
                new MtpTestResult("ModuleA / Test", "Failed", "Assertion failed") { Id = "1", },
                new MtpTestResult("ModuleB / Test", "Passed", null) { Id = "1", },
            });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Trx_ReadsNestedReportsAndExposesFailureDetails()
    {
        var directory = Directory.CreateTempSubdirectory("repom-trx-tests-");
        try
        {
            var module = directory.CreateSubdirectory("module");
            File.WriteAllText(Path.Combine(module.FullName, "run.trx"), """
                <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                  <TestDefinitions>
                    <UnitTest id="t1" storage="C:\out\My.Tests.dll"><TestMethod className="My.Tests.CalculatorTests" name="Adds" /></UnitTest>
                  </TestDefinitions>
                  <Results>
                    <UnitTestResult executionId="e1" testId="t1" testName="A" outcome="Failed" duration="00:00:01">
                      <Output><StdOut>Hello</StdOut><ErrorInfo><Message>Assertion failed</Message><StackTrace>Trace</StackTrace></ErrorInfo></Output>
                    </UnitTestResult>
                  </Results>
                </TestRun>
                """);

            MtpTestResults.ReadTrx(directory.FullName, NullLogger.Instance).Should().ContainSingle().Which
                .Should().Be(new MtpTestResult("A", "Failed", string.Join(Environment.NewLine, "00:00:01", "Assertion failed", "Trace"))
                {
                    Id = "e1",
                    Module = "My.Tests",
                    DisplayName = "A",
                    Namespace = "My.Tests",
                    TypeName = "CalculatorTests",
                    MethodName = "Adds",
                    Duration = TimeSpan.FromSeconds(1),
                    Message = "Assertion failed",
                    StackTrace = "Trace",
                    Output = "Hello",
                });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void Reporter_ReadsStructuredTestDetails()
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-tests-");
        try
        {
            File.WriteAllLines(Path.Combine(directory.FullName, "a.jsonl"),
            [
                JsonSerializer.Serialize(new TestEvent(1, "1", "My.Tests / Adds", "Failed", "full exception")
                {
                    Module = "My.Tests",
                    DisplayName = "Adds",
                    Namespace = "My",
                    TypeName = "CalculatorTests",
                    MethodName = "Adds",
                    DurationMs = 12.5,
                    Message = "Expected 3",
                    StackTrace = "at Adds()",
                    StandardOutput = "out",
                    StandardError = "err",
                }),
            ]);

            MtpTestResults.ReadReporter(directory.FullName, NullLogger.Instance, finished: true).Should().ContainSingle().Which
                .Should().Be(new MtpTestResult("My.Tests / Adds", "Failed", "full exception")
                {
                    Id = "1",
                    Module = "My.Tests",
                    DisplayName = "Adds",
                    Namespace = "My",
                    TypeName = "CalculatorTests",
                    MethodName = "Adds",
                    Duration = TimeSpan.FromMilliseconds(12.5),
                    Message = "Expected 3",
                    StackTrace = "at Adds()",
                    Output = "out" + Environment.NewLine + "err",
                });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reporter_ContinuesPastUnreadableFilesAndWarnsAboutInvalidDataAtCompletion(bool finished)
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-tests-");
        try
        {
            using var locked = File.Create(Path.Combine(directory.FullName, "locked.jsonl"));
            using (var oversized = File.Create(Path.Combine(directory.FullName, "oversized.jsonl")))
            {
                oversized.SetLength(16 * 1024 * 1024 + 1);
            }

            File.WriteAllLines(Path.Combine(directory.FullName, "events.jsonl"),
            [
                "null",
                JsonSerializer.Serialize(new TestEvent(2, "1", "Future event version", "Passed", null)),
                JsonSerializer.Serialize(new TestEvent(1, "", "Missing ID", "Passed", null)),
                JsonSerializer.Serialize(new TestEvent(1, "1", "", "Passed", null)),
                JsonSerializer.Serialize(new TestEvent(1, "1", "Missing state", "", null)),
                JsonSerializer.Serialize(new TestEvent(1, "1", "Valid test", "Passed", null)),
                """{"Version":1,"Id":""",
            ]);
            var logger = new WarningLogger();

            MtpTestResults.ReadReporter(directory.FullName, logger, finished).Should().ContainSingle().Which
                .Should().Be(new MtpTestResult("Valid test", "Passed", null) { Id = "1", });
            logger.Warnings.Should().ContainSingle(warning => warning.Contains("locked.jsonl", StringComparison.Ordinal))
                .And.HaveCount(finished ? 3 : 1);
            if (finished)
            {
                logger.Warnings.Should().Contain(warning => warning.Contains("exceeded the size limit", StringComparison.Ordinal))
                    .And.Contain(warning => warning.Contains("Invalid RepoM test event", StringComparison.Ordinal));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S5332", Justification = "Standard TRX XML namespace identifier; no HTTP request is made. HTTPS would identify a different namespace.")]
    public void Trx_PrefersMergedReportsAndKeepsLeafResultsWhenSomeReportsAreInvalid()
    {
        var directory = Directory.CreateTempSubdirectory("repom-trx-tests-");
        try
        {
            const string NAMESPACE = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
            var merged = directory.CreateSubdirectory("merged");
            File.WriteAllText(Path.Combine(merged.FullName, "results.trx"), $"""
                <TestRun xmlns="{NAMESPACE}">
                  <Results>
                    <UnitTestResult testName="Parent" outcome="Failed">
                      <InnerResults><UnitTestResult testName="Child" outcome="NotExecuted" /></InnerResults>
                    </UnitTestResult>
                    <UnitTestResult outcome="Passed" />
                    <UnitTestResult testName="Missing outcome" />
                  </Results>
                </TestRun>
                """);
            File.WriteAllText(Path.Combine(merged.FullName, "empty.trx"), $"""<TestRun xmlns="{NAMESPACE}"/>""");
            File.WriteAllText(Path.Combine(merged.FullName, "other.trx"), "<other/>");
            File.WriteAllText(Path.Combine(merged.FullName, "broken.trx"), "<TestRun>");
            File.WriteAllText(Path.Combine(directory.FullName, "per-module.trx"), $"""
                <TestRun xmlns="{NAMESPACE}">
                  <Results><UnitTestResult testName="Duplicate module result" outcome="Passed" /></Results>
                </TestRun>
                """);
            var logger = new WarningLogger();

            MtpTestResults.ReadTrx(directory.FullName, logger).Should().ContainSingle().Which
                .Should().Be(new MtpTestResult("Child", "Skipped", string.Empty) { DisplayName = "Child", });
            logger.Warnings.Should().HaveCount(2)
                .And.Contain(warning => warning.Contains("Unrecognized TRX document", StringComparison.Ordinal))
                .And.Contain(warning => warning.Contains("Could not read TRX report", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class WarningLogger : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
