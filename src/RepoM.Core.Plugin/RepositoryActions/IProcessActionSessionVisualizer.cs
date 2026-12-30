namespace RepoM.Core.Plugin.RepositoryActions;

using System;
using System.Diagnostics;

public interface IProcessActionSessionVisualizer : IProcessActionVisualizer
{
    IProcessActionVisualizationSession Prepare(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options);
}

public interface IProcessActionVisualizationSession : IDisposable
{
    void Show(ProcessActionResult result);
}
