namespace RepoM.Core.Plugin;

using System;
using System.Threading.Tasks;

/// <summary>
/// Provides application notification streams. Notifications are delivered outside the UI thread.
/// </summary>
public interface IApplicationEvents
{
    /// <summary>
    /// Gets a stream of notifications of the requested type. Exceptions thrown during synchronous
    /// notification delivery are logged without affecting other subscribers. Use <see cref="SubscribeAsync{TEvent}"/>
    /// for task-returning handlers; an async-void observer cannot report its failures to the host.
    /// </summary>
    IObservable<TEvent> Observe<TEvent>();

    /// <summary>
    /// Subscribes an asynchronous handler to a notification stream. Handler invocations may overlap;
    /// handler exceptions are logged independently without terminating the subscription. Stream errors
    /// are logged and terminate it. Disposing does not cancel handlers already running.
    /// </summary>
    IDisposable SubscribeAsync<TEvent>(IObservable<TEvent> source, Func<TEvent, Task> handler);
}
