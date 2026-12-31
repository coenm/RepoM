namespace RepoM.Core.Plugin.RepositoryActions;

public sealed record ProcessActionResult(
    string ActionName,
    string RepositoryPath,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool OutputTruncated,
    string? Error)
{
    public bool Succeeded => ExitCode == 0 && Error is null;
}
