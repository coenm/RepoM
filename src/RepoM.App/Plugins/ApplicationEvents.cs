namespace RepoM.App.Plugins;

using System;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin;

internal sealed class ApplicationEvents(ILogger logger) : IApplicationEvents
{
    private readonly ISubject<object> _events = Subject.Synchronize(new Subject<object>());

    public IObservable<TEvent> Observe<TEvent>()
    {
        return Observable.Create<TEvent>(observer =>
            _events.OfType<TEvent>()
                .ObserveOn(Scheduler.Default)
                .Subscribe(value =>
                {
                    try
                    {
                        observer.OnNext(value);
                    }
                    catch (Exception exception)
                    {
                        logger.LogError(exception, "Application event handler failed for {EventType}.", typeof(TEvent).Name);
                    }
                }));
    }

    public IDisposable SubscribeAsync<TEvent>(IObservable<TEvent> source, Func<TEvent, Task> handler)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(handler);
        return source.ObserveOn(Scheduler.Default).Subscribe(
            value => _ = InvokeAsync(value, handler),
            exception => logger.LogError(exception, "Application event stream failed for {EventType}.", typeof(TEvent).Name));
    }

    internal void Publish<TEvent>(TEvent value) where TEvent : notnull => _events.OnNext(value);

    private async Task InvokeAsync<TEvent>(TEvent value, Func<TEvent, Task> handler)
    {
        try
        {
            await handler(value).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Application event handler failed for {EventType}.", typeof(TEvent).Name);
        }
    }
}
