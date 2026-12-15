namespace RepoM.App.Tests.TestFramework;

using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using RepoM.Tests.TestFramework;
using Xunit;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RepositoryWpfStaCollection : ICollectionFixture<RepositoryWpfStaFixture>
{
    public const string Name = "Repository WPF scenarios";
}

public sealed class RepositoryWpfStaFixture : IAsyncLifetime
{
    private readonly TaskCompletionSource<Dispatcher> _dispatcherReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _dispatcherStopped =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IDisposable? _desktop;

    public ValueTask InitializeAsync()
    {
        var thread = new Thread(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            _dispatcherReady.SetResult(dispatcher);
            application.Run();
            _dispatcherStopped.SetResult();
        })
        {
            IsBackground = true,
            Name = "RepoM repository WPF test dispatcher",
        };
        thread.SetApartmentState(ApartmentState.STA);
        _desktop = WpfDesktopAttribute.Acquire();

        try
        {
            thread.Start();
        }
        catch
        {
            _desktop.Dispose();
            _desktop = null;
            throw;
        }

        return new ValueTask(_dispatcherReady.Task);
    }

    public async Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Dispatcher dispatcher = await _dispatcherReady.Task;
        await dispatcher.InvokeAsync(action).Task.Unwrap();
    }

    public async ValueTask DisposeAsync()
    {
        if (_desktop == null)
        {
            return;
        }

        try
        {
            Dispatcher dispatcher = await _dispatcherReady.Task;
            await dispatcher.InvokeAsync(() => Application.Current.Shutdown(), DispatcherPriority.ApplicationIdle)
                .Task.WaitAsync(TimeSpan.FromSeconds(10));
            await _dispatcherStopped.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            _desktop.Dispose();
        }
    }
}
