namespace RepoM.MtpReporter;

using System;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;

public static class ReporterBuilderHook
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] args)
    {
        var directory = Environment.GetEnvironmentVariable(TestEvent.DIRECTORY_VARIABLE);
        if (!string.IsNullOrEmpty(directory))
        {
            builder.TestHost.AddDataConsumer(_ => new Reporter(directory));
        }
    }

    private sealed class Reporter(string directory) : IDataConsumer
    {
        private readonly SemaphoreSlim _write = new(1);
        private readonly string _file = Path.Combine(directory, $"{Environment.ProcessId}-{Guid.NewGuid():N}.jsonl");
        private readonly string? _module = Assembly.GetEntryAssembly()?.GetName().Name;
        private bool _unavailable;

        public string Uid => "RepoM.MtpReporter";
        public string Version => "1.0";
        public string DisplayName => "RepoM MTP reporter";
        public string Description => "Writes test updates to the RepoM run directory.";
        public Type[] DataTypesConsumed => [typeof(TestNodeUpdateMessage)];
        public Task<bool> IsEnabledAsync() => Task.FromResult(true);

        public async Task ConsumeAsync(IDataProducer dataProducer, IData value, CancellationToken cancellationToken)
        {
            if (value is not TestNodeUpdateMessage update)
            {
                return;
            }

            var node = update.TestNode;
            var state = node.Properties.Single<TestNodeStateProperty>();
            var (outcome, details) = state switch
            {
                DiscoveredTestNodeStateProperty => ("Discovered", null),
                InProgressTestNodeStateProperty => ("Running", null),
                PassedTestNodeStateProperty => ("Passed", null),
                SkippedTestNodeStateProperty => ("Skipped", state.Explanation),
                FailedTestNodeStateProperty failed => ("Failed", failed.Exception?.ToString() ?? state.Explanation),
                ErrorTestNodeStateProperty error => ("Error", error.Exception?.ToString() ?? state.Explanation),
                TimeoutTestNodeStateProperty timeout => ("Timeout", timeout.Exception?.ToString() ?? state.Explanation),
                _ => (null, null),
            };
            if (outcome is null)
            {
                return;
            }

            var name = _module is null ? node.DisplayName : $"{_module} / {node.DisplayName}";
            var line = JsonSerializer.Serialize(new TestEvent(TestEvent.SCHEMA_VERSION, node.Uid.Value, name, outcome, details));
            await _write.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_unavailable)
                {
                    await File.AppendAllTextAsync(_file, line + "\n", cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _unavailable = true;
                await Console.Error.WriteLineAsync($"RepoM MTP reporter stopped writing test events: {e.Message}");
            }
            finally
            {
                _write.Release();
            }
        }
    }
}
