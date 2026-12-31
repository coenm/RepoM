namespace RepoM.Core.Plugin.RepositoryActions;

/// <summary>Displays a completed process action. The caller may be on a background thread.</summary>
public interface IProcessActionVisualizer
{
    string Name { get; }

    void Show(ProcessActionResult result, ProcessVisualizationOptions options);
}
