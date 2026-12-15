namespace RepoM.App.Tests.Plugins;

using System;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using RepoM.App.Plugins;
using RepoM.Core.Plugin;
using Xunit;

public class ApplicationEventsTests
{
    [Fact]
    public async Task Observable_ShouldRunOffPublisherThreadAndIsolateFailures()
    {
        var logger = new TestLogger();
        var events = new ApplicationEvents(logger);
        var received = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int publisherThread = 0;
        using IDisposable failing = events.Observe<WindowShownEvent>().Subscribe(_ => throw new InvalidOperationException("failed"));
        using IDisposable healthy = events.Observe<WindowShownEvent>().Where(_ => true)
            .Subscribe(_ => received.TrySetResult(Environment.CurrentManagedThreadId));

        var thread = new Thread(() =>
        {
            publisherThread = Environment.CurrentManagedThreadId;
            events.Publish(new WindowShownEvent());
        });
        thread.Start();
        thread.Join();
        int handlerThread = await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Exception exception = await logger.Failure.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        handlerThread.Should().NotBe(publisherThread);
        exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task AsyncHandler_ShouldLogFailureAndReceiveSubsequentEvents()
    {
        var logger = new TestLogger();
        var events = new ApplicationEvents(logger);
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var otherReceived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        using IDisposable other = events.SubscribeAsync(events.Observe<WindowShownEvent>(), _ =>
        {
            otherReceived.TrySetResult();
            return Task.CompletedTask;
        });
        using IDisposable subscription = events.SubscribeAsync(events.Observe<WindowShownEvent>(), _ =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                return Task.FromException(new InvalidOperationException("failed"));
            }

            received.TrySetResult();
            return Task.CompletedTask;
        });

        events.Publish(new WindowShownEvent());
        (await logger.Failure.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Should().BeOfType<InvalidOperationException>();
        await otherReceived.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        events.Publish(new WindowShownEvent());
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        calls.Should().Be(2);
    }

    [Fact]
    public async Task DisposeAsyncSubscription_ShouldLetRunningHandlerFinish()
    {
        var events = new ApplicationEvents(new TestLogger());
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (events.SubscribeAsync(events.Observe<WindowShownEvent>(), async _ =>
            {
                started.TrySetResult();
                await release.Task;
                completed.TrySetResult();
            }))
        {
            events.Publish(new WindowShownEvent());
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);    
        }

        release.SetResult();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        completed.Task.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task AsyncHandler_ShouldNotQueueEventsBehindRunningWork()
    {
        var events = new ApplicationEvents(new TestLogger());
        using var gate = new SemaphoreSlim(1, 1);
        var firstStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var skipped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        using IDisposable subscription = events.SubscribeAsync(events.Observe<WindowShownEvent>(), async _ =>
        {
            if (!await gate.WaitAsync(0))
            {
                skipped.TrySetResult();
                return;
            }

            try
            {
                Interlocked.Increment(ref started);
                firstStarted.TrySetResult();
                await releaseFirst.Task;
            }
            finally
            {
                gate.Release();
                firstCompleted.TrySetResult();
            }
        });

        events.Publish(new WindowShownEvent());
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        events.Publish(new WindowShownEvent());
        await skipped.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        releaseFirst.SetResult();
        await firstCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Volatile.Read(ref started).Should().Be(1);
    }

    [Fact]
    public async Task DisposedSubscription_ShouldNotReceiveEvents()
    {
        var events = new ApplicationEvents(new TestLogger());
        int calls = 0;
        IDisposable subscription = events.Observe<WindowShownEvent>().Subscribe(_ => Interlocked.Increment(ref calls));
        subscription.Dispose();
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using IDisposable healthy = events.Observe<WindowShownEvent>().Subscribe(_ => received.TrySetResult());

        events.Publish(new WindowShownEvent());
        await received.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Volatile.Read(ref calls).Should().Be(0);
    }

    private sealed class TestLogger : ILogger
    {
        public TaskCompletionSource<Exception> Failure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception != null)
            {
                Failure.TrySetResult(exception);
            }
        }
    }
}
