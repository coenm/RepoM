namespace RepoM.Core.Plugin.RepositoryActions;

using System;
using System.Diagnostics;

public interface IProcessActionSessionVisualizer : IProcessActionVisualizer
{
    IProcessActionVisualizationSession Prepare(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options);
}

public interface IProcessActionVisualizationSession : IDisposable
{
    /// <summary>Receives the latest bounded snapshot of one output stream, potentially from concurrent reader threads.</summary>
    void UpdateOutput(string text, bool isStandardError, bool truncated);

    void Show(ProcessActionResult result);
}
