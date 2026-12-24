namespace RepoM.Plugin.AzureDevOps;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using RepoM.Core.Plugin;
using RepoM.Plugin.AzureDevOps.Internal;

[UsedImplicitly]
internal class AzureDevOpsModule : IModule
{
    private readonly IAzureDevOpsPullRequestService _service;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock _sync = new();
    private readonly HashSet<Task> _refreshes = [];
    private readonly IDisposable? _subscription;
    private bool _stopped;

    public AzureDevOpsModule(IAzureDevOpsPullRequestService service, IAzureDevopsConfiguration configuration, IApplicationEvents events)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(events);
        if (configuration.RefreshOnShow)
        {
            _subscription = events.SubscribeAsync(events.Observe<WindowShownEvent>(), OnWindowShownAsync);
        }
    }

    public async Task StartAsync()
    {
        try
        {
            await _service.InitializeAsync().ConfigureAwait(false);
            _ready.TrySetResult();
        }
        catch
        {
            _ready.TrySetCanceled();
            throw;
        }
    }

    public Task StopAsync()
    {
        lock (_sync)
        {
            _stopped = true;
            _subscription?.Dispose();
            _ready.TrySetCanceled();
            return Task.WhenAll(_refreshes.ToArray());
        }
    }

    private Task OnWindowShownAsync(WindowShownEvent _)
    {
        lock (_sync)
        {
            if (_stopped)
            {
                return Task.CompletedTask;
            }

            Task refresh = RefreshWhenReadyAsync();
            _refreshes.Add(refresh);
            return TrackRefreshAsync(refresh);
        }
    }

    private async Task RefreshWhenReadyAsync()
    {
        try
        {
            await _ready.Task.ConfigureAwait(false);
        }
        catch (TaskCanceledException) when (_ready.Task.IsCanceled)
        {
            return;
        }

        await _service.RefreshAsync().ConfigureAwait(false);
    }

    private async Task TrackRefreshAsync(Task refresh)
    {
        try
        {
            await refresh.ConfigureAwait(false);
        }
        finally
        {
            lock (_sync)
            {
                _refreshes.Remove(refresh);
            }
        }
    }
}