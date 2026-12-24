namespace RepoM.Core.Repositories;

using System;
using RepoM.Core.Repositories.Scanning;

public sealed record RepositoryMonitorServiceConfiguration
{
    private readonly bool _enableWorktrees;
    private readonly Func<bool>? _enableWorktreesProvider;

    public RepositoryMonitorServiceConfiguration(
        TimeSpan snapshotSaveDebounceInterval,
        bool enableWorktrees = false,
        IRepositoryFamilyResolver? familyResolver = null,
        Func<bool>? enableWorktreesProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(snapshotSaveDebounceInterval, TimeSpan.Zero);

        SnapshotSaveDebounceInterval = snapshotSaveDebounceInterval;
        _enableWorktrees = enableWorktrees;
        _enableWorktreesProvider = enableWorktreesProvider;
        FamilyResolver = enableWorktrees || enableWorktreesProvider != null
            ? familyResolver ?? throw new ArgumentNullException(nameof(familyResolver))
            : familyResolver;
    }

    public TimeSpan SnapshotSaveDebounceInterval { get; }

    public bool EnableWorktrees => _enableWorktreesProvider?.Invoke() ?? _enableWorktrees;

    public IRepositoryFamilyResolver? FamilyResolver { get; }
}
