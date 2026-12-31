namespace RepoM.StartupPlugin.Demo;

using System;
using System.Collections.Generic;
using Microsoft.Extensions.Logging;
using RepoM.Api.RepositoryActions;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;

/// <summary>Simulates repository commands without constructing or invoking the real executor.</summary>
public sealed class DemoCommandExecutorDecorator<TCommand> : ICommandExecutor<TCommand>
    where TCommand : IRepositoryCommand
{
    private readonly ILogger _logger;
    private readonly IEnumerable<IProcessActionVisualizer> _visualizers;

    public DemoCommandExecutorDecorator(
        Func<ICommandExecutor<TCommand>> decoratee, ILogger logger, IEnumerable<IProcessActionVisualizer> visualizers)
    {
        ArgumentNullException.ThrowIfNull(decoratee);
        _ = decoratee;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _visualizers = visualizers ?? throw new ArgumentNullException(nameof(visualizers));
    }

    public void Execute(IRepository repository, TCommand action)
    {
        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Demo: simulated {Command} for {Repository}; no external action was performed.",
                typeof(TCommand).Name, repository.Name);
        }

        if (action is VisualizedProcessRepositoryCommand command)
        {
            var visualizer = ProcessActionPresentation.Resolve(_visualizers, command);
            var result = new ProcessActionResult(command.Name, repository.Path, 0,
                $"Demo: simulated '{command.Executable} {command.Arguments}'. No external process was started.",
                string.Empty, false, null);
            ProcessActionPresentation.Show(visualizer, result, command.Options);
        }
    }
}
