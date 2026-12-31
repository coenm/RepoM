namespace RepoM.MtpReporter.Tests;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Meziantou.Xunit.v3;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.TestHost;
using Xunit;

[DisableParallelization]
public class ReporterBuilderHookTests
{
    private const string DIRECTORY_VARIABLE = "REPOM_TEST_EVENTS_DIRECTORY";

    [Fact]
    public async Task AddExtensions_OnlyRegistersWithAnEventDirectoryAndWritesTestUpdates()
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-reporter-");
        try
        {
            Register(null).Should().BeEmpty();
            var reporter = Register(directory.FullName).Should().ContainSingle().Which(A.Dummy<IServiceProvider>());
            reporter.DataTypesConsumed.Should().Equal(typeof(TestNodeUpdateMessage));
            (await reporter.IsEnabledAsync()).Should().BeTrue();
            var producer = A.Dummy<IDataProducer>();
            var token = TestContext.Current.CancellationToken;
            await reporter.ConsumeAsync(producer, A.Dummy<IData>(), token);
            foreach (var state in new TestNodeStateProperty[]
            {
                DiscoveredTestNodeStateProperty.CachedInstance,
                InProgressTestNodeStateProperty.CachedInstance,
                PassedTestNodeStateProperty.CachedInstance,
                new SkippedTestNodeStateProperty("Disabled"),
                new FailedTestNodeStateProperty("Unexpected result"),
                new FailedTestNodeStateProperty(new InvalidOperationException("Assertion failed"), "Fallback"),
                new ErrorTestNodeStateProperty(new InvalidOperationException("Host failed"), "Fallback"),
                new ErrorTestNodeStateProperty("Host unavailable"),
                new TimeoutTestNodeStateProperty(new TimeoutException("Test timed out"), "Fallback"),
                new TimeoutTestNodeStateProperty("Time limit reached"),
                new UnrecognizedTestState(),
            })
            {
                await reporter.ConsumeAsync(producer, CreateUpdate(state), token);
            }

            var file = Directory.GetFiles(directory.FullName, "*.jsonl").Should().ContainSingle().Which;
            var lines = await File.ReadAllLinesAsync(file, token);
            var updates = lines.Select(line => JsonSerializer.Deserialize<JsonElement>(line)).ToArray();
            updates.Select(update => update.GetProperty("State").GetString()).Should()
                .Equal("Discovered", "Running", "Passed", "Skipped", "Failed", "Failed", "Error", "Error", "Timeout", "Timeout");
            updates.Should().OnlyContain(update => update.GetProperty("Version").GetInt32() == 1
                && update.GetProperty("Id").GetString() == "test-1"
                && update.GetProperty("Name").GetString() == "RepoM.MtpReporter.Tests / Sample test");
            updates.Select(update => update.GetProperty("Details").GetString()).Should().Equal(
                null, null, null, "Disabled", "Unexpected result", "System.InvalidOperationException: Assertion failed",
                "System.InvalidOperationException: Host failed", "Host unavailable", "System.TimeoutException: Test timed out", "Time limit reached");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ConsumeAsync_WritesStructuredTestDetails()
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-reporter-");
        try
        {
            var reporter = Register(directory.FullName).Should().ContainSingle().Which(A.Dummy<IServiceProvider>());
            var token = TestContext.Current.CancellationToken;
            InvalidOperationException exception;
            try
            {
                throw new InvalidOperationException("Expected 3", new ArgumentException("inner"));
            }
            catch (InvalidOperationException e)
            {
                exception = e;
            }

            var start = DateTimeOffset.UtcNow;
            var node = new TestNode
            {
                Uid = new TestNodeUid("test-1"),
                DisplayName = "Adds(a: 1)",
                Properties = new PropertyBag(
                    new FailedTestNodeStateProperty(exception, "Fallback"),
                    new TestMethodIdentifierProperty("My.Tests", "My.Tests.Math", "CalculatorTests", "Adds", 0, ["System.Int32"], "System.Void"),
                    new TimingProperty(new TimingInfo(start, start.AddMilliseconds(25), TimeSpan.FromMilliseconds(25))),
                    new StandardOutputProperty("hello"),
                    new StandardErrorProperty("warning")),
            };
            await reporter.ConsumeAsync(A.Dummy<IDataProducer>(), new TestNodeUpdateMessage(new SessionUid("session-1"), node), token);

            var line = (await File.ReadAllLinesAsync(Directory.GetFiles(directory.FullName, "*.jsonl").Single(), token)).Single();
            var update = JsonSerializer.Deserialize<JsonElement>(line);
            update.GetProperty("Module").GetString().Should().Be("RepoM.MtpReporter.Tests");
            update.GetProperty("DisplayName").GetString().Should().Be("Adds(a: 1)");
            update.GetProperty("Namespace").GetString().Should().Be("My.Tests.Math");
            update.GetProperty("TypeName").GetString().Should().Be("CalculatorTests");
            update.GetProperty("MethodName").GetString().Should().Be("Adds");
            update.GetProperty("DurationMs").GetDouble().Should().Be(25);
            update.GetProperty("Message").GetString().Should().Be("Expected 3");
            update.GetProperty("StackTrace").GetString().Should().StartWith(" ---> System.ArgumentException: inner")
                .And.Contain(nameof(ConsumeAsync_WritesStructuredTestDetails));
            update.GetProperty("StandardOutput").GetString().Should().Be("hello");
            update.GetProperty("StandardError").GetString().Should().Be("warning");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConsumeAsync_StopsReportingAfterAnIoFailure(bool destinationIsDirectory)
    {
        var directory = Directory.CreateTempSubdirectory("repom-mtp-reporter-");
        try
        {
            var destination = Path.Combine(directory.FullName, "events");
            var reporter = Register(destination).Should().ContainSingle().Which(A.Dummy<IServiceProvider>());
            var producer = A.Dummy<IDataProducer>();
            var update = CreateUpdate(PassedTestNodeStateProperty.CachedInstance);
            var token = TestContext.Current.CancellationToken;

            if (destinationIsDirectory)
            {
                Directory.CreateDirectory(destination);
                await reporter.ConsumeAsync(producer, update, token);
                var file = Directory.GetFiles(destination, "*.jsonl").Should().ContainSingle().Which;
                File.Delete(file);
                Directory.CreateDirectory(file);
                await reporter.ConsumeAsync(producer, update, token);
                Directory.Delete(file);
            }
            else
            {
                await reporter.ConsumeAsync(producer, update, token);
                Directory.CreateDirectory(destination);
            }

            await reporter.ConsumeAsync(producer, update, token);

            Directory.GetFiles(destination).Should().BeEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static TestNodeUpdateMessage CreateUpdate(TestNodeStateProperty state)
        => new(new SessionUid("session-1"), new TestNode
        {
            Uid = new TestNodeUid("test-1"),
            DisplayName = "Sample test",
            Properties = new PropertyBag(state),
        });

    private sealed class UnrecognizedTestState() : TestNodeStateProperty("Unsupported state");

    private static List<Func<IServiceProvider, IDataConsumer>> Register(string? directory)
    {
        var builder = A.Fake<ITestApplicationBuilder>();
        var host = A.Fake<ITestHostManager>();
        var factories = new List<Func<IServiceProvider, IDataConsumer>>();
        A.CallTo(() => builder.TestHost).Returns(host);
        A.CallTo(() => host.AddDataConsumer(A<Func<IServiceProvider, IDataConsumer>>._))
            .Invokes((Func<IServiceProvider, IDataConsumer> factory) => factories.Add(factory));

        var previous = Environment.GetEnvironmentVariable(DIRECTORY_VARIABLE);
        try
        {
            Environment.SetEnvironmentVariable(DIRECTORY_VARIABLE, directory);
            ReporterBuilderHook.AddExtensions(builder, []);
        }
        finally
        {
            Environment.SetEnvironmentVariable(DIRECTORY_VARIABLE, previous);
        }

        return factories;
    }
}
