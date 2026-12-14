namespace RepoM.Plugin.AzureDevOps.Tests;

using System;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using RepoM.Core.Plugin;
using RepoM.Plugin.AzureDevOps.Internal;
using Xunit;

public class AzureDevOpsModuleTests
{
    [Fact]
    public async Task WindowShown_ShouldWaitForInitializationAndRefresh()
    {
        var service = A.Fake<IAzureDevOpsPullRequestService>();
        var configuration = A.Fake<IAzureDevopsConfiguration>();
        A.CallTo(() => configuration.RefreshOnShow).Returns(true);
        var events = new TestEvents();
        var initialization = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => service.InitializeAsync()).Returns(initialization.Task);
        var module = new AzureDevOpsModule(service, configuration, events);

        Task shown = events.RaiseAsync();
        Task start = module.StartAsync();
        A.CallTo(() => service.RefreshAsync()).MustNotHaveHappened();
        initialization.SetResult();
        await Task.WhenAll(start, shown);

        A.CallTo(() => service.RefreshAsync()).MustHaveHappenedOnceExactly();
        await module.StopAsync();
        events.IsSubscribed.Should().BeFalse();
    }

    [Fact]
    public async Task DisabledSetting_ShouldNotSubscribe()
    {
        var service = A.Fake<IAzureDevOpsPullRequestService>();
        var events = new TestEvents();
        var module = new AzureDevOpsModule(service, A.Fake<IAzureDevopsConfiguration>(), events);

        await module.StartAsync();
        events.IsSubscribed.Should().BeFalse();
        A.CallTo(() => service.RefreshAsync()).MustNotHaveHappened();
        await module.StopAsync();
    }

    [Fact]
    public async Task StopDuringInitialization_ShouldDiscardPendingWindowEvent()
    {
        var service = A.Fake<IAzureDevOpsPullRequestService>();
        var configuration = A.Fake<IAzureDevopsConfiguration>();
        A.CallTo(() => configuration.RefreshOnShow).Returns(true);
        var events = new TestEvents();
        var initialization = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => service.InitializeAsync()).Returns(initialization.Task);
        var module = new AzureDevOpsModule(service, configuration, events);

        Task start = module.StartAsync();
        Task shown = events.RaiseAsync();
        await module.StopAsync();
        await shown;
        initialization.SetResult();
        await start;

        A.CallTo(() => service.RefreshAsync()).MustNotHaveHappened();
        events.IsSubscribed.Should().BeFalse();
    }

    [Fact]
    public async Task Stop_ShouldWaitForRefreshAndIgnoreLaterEvents()
    {
        var service = A.Fake<IAzureDevOpsPullRequestService>();
        var configuration = A.Fake<IAzureDevopsConfiguration>();
        A.CallTo(() => configuration.RefreshOnShow).Returns(true);
        var events = new TestEvents();
        var refresh = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => service.RefreshAsync()).Returns(refresh.Task);
        var module = new AzureDevOpsModule(service, configuration, events);
        await module.StartAsync();

        Task shown = events.RaiseAsync();
        Task stop = module.StopAsync();
        stop.IsCompleted.Should().BeFalse();
        await events.RaiseAsync();
        refresh.SetResult();
        await Task.WhenAll(shown, stop);
        A.CallTo(() => service.RefreshAsync()).MustHaveHappenedOnceExactly();
    }

    private sealed class TestEvents : IApplicationEvents
    {
        private Func<WindowShownEvent, Task>? _handler;
        public bool IsSubscribed => _handler != null;

        public IObservable<TEvent> Observe<TEvent>()
        {
            return A.Fake<IObservable<TEvent>>();
        }

        public IDisposable SubscribeAsync<TEvent>(IObservable<TEvent> source, Func<TEvent, Task> handler)
        {
            if (typeof(TEvent) != typeof(WindowShownEvent))
            {
                throw new InvalidOperationException("Unexpected event type.");
            }

            _handler = value => handler((TEvent)(object)value);
            return new Subscription(() => _handler = null);
        }

        public Task RaiseAsync()
        {
            return _handler?.Invoke(new WindowShownEvent()) ?? Task.CompletedTask;
        }

        private sealed class Subscription(Action dispose) : IDisposable
        {
            public void Dispose() => dispose();
        }
    }
}
