namespace RepoM.Api.RepositoryActions;

using System;
using System.Collections.Generic;
using System.Linq;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;

public static class ProcessActionPresentation
{
    public static IProcessActionVisualizer Resolve(
        IEnumerable<IProcessActionVisualizer> visualizers, VisualizedProcessRepositoryCommand command)
    {
        var matches = visualizers.Where(v => string.Equals(v.Name, command.Visualizer, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length != 1)
        {
            throw new InvalidOperationException($"Action '{command.Name}' requires exactly one registration for visualizer '{command.Visualizer}', but found {(matches.Length == 0 ? "none" : "multiple")}.");
        }

        ValidateOptions(command.Name, command.Options);
        return matches[0];
    }

    public static void ValidateOptions(string name, ProcessVisualizationOptions options)
    {
        if (options.Opacity is not (>= 0 and <= 1) || options.CloseAfterSeconds < 0)
        {
            throw new InvalidOperationException($"Action '{name}' has invalid visualizer options: opacity must be between 0 and 1 and close-after-seconds cannot be negative.");
        }
    }

    public static void Show(IProcessActionVisualizer visualizer, ProcessActionResult result, ProcessVisualizationOptions options)
    {
        if (result.Succeeded ? options.ShowOnSuccess : options.ShowOnFailure)
        {
            visualizer.Show(result, options);
        }
    }
}
