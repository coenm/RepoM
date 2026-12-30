namespace RepoM.Core.Plugin.RepositoryActions;

public sealed class ProcessVisualizationOptions
{
    public bool ShowOnSuccess { get; init; }

    public bool ShowOnFailure { get; init; } = true;

    public int CloseAfterSeconds { get; init; } = 8;

    public bool Selectable { get; init; } = true;

    public double Opacity { get; init; } = 0.95;
}
