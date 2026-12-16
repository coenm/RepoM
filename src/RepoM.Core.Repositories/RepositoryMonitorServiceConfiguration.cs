namespace RepoM.Core.Repositories;

using System;

public sealed record RepositoryMonitorServiceConfiguration
{
    public RepositoryMonitorServiceConfiguration(TimeSpan snapshotSaveDebounceInterval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(snapshotSaveDebounceInterval, TimeSpan.Zero);

        SnapshotSaveDebounceInterval = snapshotSaveDebounceInterval;
    }

    public TimeSpan SnapshotSaveDebounceInterval { get; }
}
