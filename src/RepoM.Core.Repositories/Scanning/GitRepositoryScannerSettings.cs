namespace RepoM.Core.Repositories.Scanning;

using System;

public record GitRepositoryScannerSettings
{
    private readonly bool _includeWorktreeCandidates;
    private readonly Func<bool>? _includeWorktreeCandidatesProvider;

    public GitRepositoryScannerSettings(int degreeOfParallelism, bool includeWorktreeCandidates = false,
        Func<bool>? includeWorktreeCandidatesProvider = null)
    {
        DegreeOfParallelism = degreeOfParallelism >= 1
            ? degreeOfParallelism
            : throw new ArgumentOutOfRangeException(nameof(degreeOfParallelism), degreeOfParallelism, "Degree of parallelism must be at least 1.");
        _includeWorktreeCandidates = includeWorktreeCandidates;
        _includeWorktreeCandidatesProvider = includeWorktreeCandidatesProvider;
    }

    public int DegreeOfParallelism { get; }

    public bool IncludeWorktreeCandidates => _includeWorktreeCandidatesProvider?.Invoke() ?? _includeWorktreeCandidates;
}
