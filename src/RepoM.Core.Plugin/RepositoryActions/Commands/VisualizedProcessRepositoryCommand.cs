namespace RepoM.Core.Plugin.RepositoryActions.Commands;

public sealed record VisualizedProcessRepositoryCommand(
    string Name,
    string Executable,
    string Arguments,
    string Visualizer,
    ProcessVisualizationOptions Options) : IRepositoryCommand;
