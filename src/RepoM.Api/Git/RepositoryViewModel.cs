namespace RepoM.Api.Git;

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Repositories.Adapters;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Favorite;

[DebuggerDisplay("{Name} @{Path}")]
public sealed class RepositoryViewModel : IRepositoryView, INotifyPropertyChanged, IDisposable
{
    private static readonly PropertyChangedEventArgs _nameArgs = new(nameof(Name));
    private static readonly PropertyChangedEventArgs _currentBranchArgs = new(nameof(CurrentBranch));
    private static readonly PropertyChangedEventArgs _statusArgs = new(nameof(Status));
    private static readonly PropertyChangedEventArgs _branchWithStatusArgs = new(nameof(BranchWithStatus));
    private static readonly PropertyChangedEventArgs _aheadByArgs = new(nameof(AheadBy));
    private static readonly PropertyChangedEventArgs _behindByArgs = new(nameof(BehindBy));
    private static readonly PropertyChangedEventArgs _branchesArgs = new(nameof(Branches));
    private static readonly PropertyChangedEventArgs _localUntrackedArgs = new(nameof(LocalUntracked));
    private static readonly PropertyChangedEventArgs _localModifiedArgs = new(nameof(LocalModified));
    private static readonly PropertyChangedEventArgs _localMissingArgs = new(nameof(LocalMissing));
    private static readonly PropertyChangedEventArgs _localAddedArgs = new(nameof(LocalAdded));
    private static readonly PropertyChangedEventArgs _localStagedArgs = new(nameof(LocalStaged));
    private static readonly PropertyChangedEventArgs _localRemovedArgs = new(nameof(LocalRemoved));
    private static readonly PropertyChangedEventArgs _stashCountArgs = new(nameof(StashCount));
    private static readonly PropertyChangedEventArgs _hasUnpushedChangesArgs = new(nameof(HasUnpushedChanges));
    private static readonly PropertyChangedEventArgs _wasFoundArgs = new(nameof(WasFound));
    private static readonly PropertyChangedEventArgs _tagsArgs = new(nameof(Tags));
    private static readonly PropertyChangedEventArgs _isMonitoredArgs = new(nameof(IsMonitored));
    private static readonly PropertyChangedEventArgs _isFavoriteArgs = new(nameof(IsFavorite));
    private static readonly PropertyChangedEventArgs _isWorktreeArgs = new(nameof(IsWorktree));
    private static readonly PropertyChangedEventArgs _worktreePrimaryPathArgs = new(nameof(WorktreePrimaryPath));
    private static readonly PropertyChangedEventArgs _hasWorktreesArgs = new(nameof(HasWorktrees));
    private static readonly PropertyChangedEventArgs _worktreeCountArgs = new(nameof(WorktreeCount));
    private static readonly PropertyChangedEventArgs _hasLocalChangesArgs = new(nameof(HasLocalChanges));
    private static readonly PropertyChangedEventArgs _hasAheadCommitsArgs = new(nameof(HasAheadCommits));
    private static readonly PropertyChangedEventArgs _hasBehindCommitsArgs = new(nameof(HasBehindCommits));
    private static readonly PropertyChangedEventArgs _hasUnknownStatusArgs = new(nameof(HasUnknownStatus));
    private static readonly PropertyChangedEventArgs _isUpstreamMissingArgs = new(nameof(IsUpstreamMissing));
    private static readonly PropertyChangedEventArgs _areWorktreesExpandedArgs = new(nameof(AreWorktreesExpanded));
    private static readonly PropertyChangedEventArgs _showAllWorktreesArgs = new(nameof(ShowAllWorktrees));
    private static readonly PropertyChangedEventArgs _isFamilyFilteringArgs = new(nameof(IsFamilyFiltering));
    private static readonly PropertyChangedEventArgs _isContextOnlyArgs = new(nameof(IsContextOnly));
    private static readonly PropertyChangedEventArgs _isExpandedArgs = new(nameof(IsExpanded));
    private readonly IFavoriteService _favoriteService;
    private readonly IRepositoryMonitoringService _monitoringService;
    private readonly IRepositoryMonitoringEvents _monitoringEvents;
    private readonly RepositoryInfoAdapter _adapter;
    private RepositoryInfo _info;
    private int? _cachedRepositoryStatusCode;
    private string? _cachedRepositoryStatus;
    private string? _cachedRepositoryStatusWithBranch;
    private bool _isSynchronizing;
    private bool _isExpanded = true;
    private bool _areWorktreesExpanded = true;
    private bool _showAllWorktrees;
    private bool _isFamilyFiltering;
    private bool _isContextOnly;

    public event PropertyChangedEventHandler? PropertyChanged;

    public RepositoryViewModel(RepositoryInfo info, IFavoriteService favoriteService, IRepositoryMonitoringService monitoringService, IRepositoryMonitoringEvents monitoringEvents)
    {
        _info = info ?? throw new ArgumentNullException(nameof(info));
        _favoriteService = favoriteService ?? throw new ArgumentNullException(nameof(favoriteService));
        _monitoringService = monitoringService ?? throw new ArgumentNullException(nameof(monitoringService));
        _monitoringEvents = monitoringEvents ?? throw new ArgumentNullException(nameof(monitoringEvents));
        _adapter = new RepositoryInfoAdapter(info);
        Tags = _info.Tags.Select(tag => new TagViewModel(tag)).ToArray();
        _monitoringEvents.MonitoringChanged += OnMonitoringChanged;
        _favoriteService.FavoriteChanged += OnFavoriteChanged;
    }

    /// <summary>
    /// Updates this view model in-place with new repository info, firing
    /// <see cref="PropertyChanged"/> only for properties that actually changed.
    /// This avoids allocating a new ViewModel and allows WPF to recycle the existing UI container.
    /// </summary>
    public void Update(RepositoryInfo newInfo)
    {
        ArgumentNullException.ThrowIfNull(newInfo);

        RepositoryInfo oldInfo = _info;
        _info = newInfo;
        _adapter.UpdateInfo(newInfo);

        // Invalidate status cache so next access recomputes
        _cachedRepositoryStatusCode = null;

        NotifyScalarProperties(oldInfo, newInfo);
        NotifyCollectionProperties(oldInfo, newInfo);
        NotifyDerivedProperties(oldInfo, newInfo);
    }

    private void NotifyScalarProperties(RepositoryInfo oldInfo, RepositoryInfo newInfo)
    {
        if (oldInfo.CurrentBranch != newInfo.CurrentBranch)
        {
            PropertyChanged?.Invoke(this, _currentBranchArgs);
            PropertyChanged?.Invoke(this, _nameArgs);
        }

        NotifyIfChanged(oldInfo.AheadBy, newInfo.AheadBy, _aheadByArgs);
        NotifyIfChanged(oldInfo.BehindBy, newInfo.BehindBy, _behindByArgs);
        NotifyIfChanged(oldInfo.LocalUntracked, newInfo.LocalUntracked, _localUntrackedArgs);
        NotifyIfChanged(oldInfo.LocalModified, newInfo.LocalModified, _localModifiedArgs);
        NotifyIfChanged(oldInfo.LocalMissing, newInfo.LocalMissing, _localMissingArgs);
        NotifyIfChanged(oldInfo.LocalAdded, newInfo.LocalAdded, _localAddedArgs);
        NotifyIfChanged(oldInfo.LocalStaged, newInfo.LocalStaged, _localStagedArgs);
        NotifyIfChanged(oldInfo.LocalRemoved, newInfo.LocalRemoved, _localRemovedArgs);
        NotifyIfChanged(oldInfo.StashCount, newInfo.StashCount, _stashCountArgs);
        NotifyIfChanged(oldInfo.HasUnpushedChanges, newInfo.HasUnpushedChanges, _hasUnpushedChangesArgs);
        NotifyIfChanged(oldInfo.WasFound, newInfo.WasFound, _wasFoundArgs);
    }

    private void NotifyCollectionProperties(RepositoryInfo oldInfo, RepositoryInfo newInfo)
    {
        if (oldInfo.WorktreePrimaryPath != newInfo.WorktreePrimaryPath || !oldInfo.WorktreePaths.SequenceEqual(newInfo.WorktreePaths))
        {
            PropertyChanged?.Invoke(this, _isWorktreeArgs);
            PropertyChanged?.Invoke(this, _worktreePrimaryPathArgs);
            PropertyChanged?.Invoke(this, _hasWorktreesArgs);
            PropertyChanged?.Invoke(this, _worktreeCountArgs);
        }

        if (!oldInfo.Branches.SequenceEqual(newInfo.Branches))
        {
            PropertyChanged?.Invoke(this, _branchesArgs);
        }

        if (!oldInfo.Tags.SequenceEqual(newInfo.Tags))
        {
            Tags = newInfo.Tags.Select(tag => new TagViewModel(tag)).ToArray();
            PropertyChanged?.Invoke(this, _tagsArgs);
        }
    }

    private void NotifyDerivedProperties(RepositoryInfo oldInfo, RepositoryInfo newInfo)
    {
        NotifyIfChanged(oldInfo.HasLocalChanges, newInfo.HasLocalChanges, _hasLocalChangesArgs);
        NotifyIfChanged(HasAhead(oldInfo), HasAhead(newInfo), _hasAheadCommitsArgs);
        NotifyIfChanged(HasBehind(oldInfo), HasBehind(newInfo), _hasBehindCommitsArgs);
        NotifyIfChanged(IsStatusUnknown(oldInfo), IsStatusUnknown(newInfo), _hasUnknownStatusArgs);
        NotifyIfChanged(HasNoUpstream(oldInfo), HasNoUpstream(newInfo), _isUpstreamMissingArgs);

        // Status depends on multiple fields; always notify when the status code changed.
        if (oldInfo.GetStatusCode() != newInfo.GetStatusCode())
        {
            PropertyChanged?.Invoke(this, _statusArgs);
            PropertyChanged?.Invoke(this, _branchWithStatusArgs);
        }
    }

    private void NotifyIfChanged<T>(T oldValue, T newValue, PropertyChangedEventArgs args)
    {
        if (!Equals(oldValue, newValue))
        {
            PropertyChanged?.Invoke(this, args);
        }
    }

    public override bool Equals(object? obj)
    {
        if (obj is RepositoryViewModel other)
        {
            return string.Equals(other._info.SafePath, _info.SafePath, StringComparison.OrdinalIgnoreCase);
        }

        return ReferenceEquals(this, obj);
    }

    private void EnsureStatusCache()
    {
        var repositoryStatusCode = _info.GetStatusCode();

        if (_cachedRepositoryStatusCode == repositoryStatusCode)
        {
            return;
        }

        _cachedRepositoryStatus = StatusCompressor.Compress(_info);
        _cachedRepositoryStatusWithBranch = StatusCompressor.CompressWithBranch(_info);
        _cachedRepositoryStatusCode = repositoryStatusCode;
    }

    public bool IsFavorite => _favoriteService.IsFavorite(_info.SafePath);

    public bool IsWorktree => _info.WorktreePrimaryPath != null;

    public string? WorktreePrimaryPath => _info.WorktreePrimaryPath;

    public IReadOnlyList<string> WorktreePaths => _info.WorktreePaths;

    public bool HasWorktrees => !IsWorktree && _info.WorktreePaths.Length > 0;

    public int WorktreeCount => HasWorktrees ? _info.WorktreePaths.Length : 0;

    public bool AreWorktreesExpanded
    {
        get => _areWorktreesExpanded;
        set
        {
            if (_areWorktreesExpanded == value) return;
            _areWorktreesExpanded = value;
            PropertyChanged?.Invoke(this, _areWorktreesExpandedArgs);
        }
    }

    public bool ShowAllWorktrees
    {
        get => _showAllWorktrees;
        set
        {
            if (_showAllWorktrees == value) return;
            _showAllWorktrees = value;
            PropertyChanged?.Invoke(this, _showAllWorktreesArgs);
        }
    }

    public bool IsFamilyFiltering
    {
        get => _isFamilyFiltering;
        set
        {
            if (_isFamilyFiltering == value) return;
            _isFamilyFiltering = value;
            PropertyChanged?.Invoke(this, _isFamilyFilteringArgs);
        }
    }

    public bool IsContextOnly
    {
        get => _isContextOnly;
        set
        {
            if (_isContextOnly == value) return;
            _isContextOnly = value;
            PropertyChanged?.Invoke(this, _isContextOnlyArgs);
        }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
            {
                return;
            }

            _isExpanded = value;
            PropertyChanged?.Invoke(this, _isExpandedArgs);
        }
    }

    public void ToggleFavorite()
    {
        _favoriteService.SetFavorite(_info.SafePath, !IsFavorite);
    }

    public bool IsMonitored => _monitoringService.IsMonitored(_info.SafePath);

    public void ToggleMonitoring()
    {
        _monitoringService.SetMonitored(_info.SafePath, !IsMonitored);
    }

    public void EnableMonitoring()
    {
        _monitoringService.EnableMonitoring(_info.SafePath);
    }

    public bool IsNotBare => !_info.IsBare;

    public string Name => _info.Name + (IsSynchronizing ? SyncAppendix : string.Empty);

    public string Path => _info.Path;

    public string Location => _info.Location;

    public string CurrentBranch => _info.CurrentBranch;

    public string AheadBy => NullableIntToString(_info.AheadBy);

    public string BehindBy => NullableIntToString(_info.BehindBy);

    public bool HasLocalChanges => _info.HasLocalChanges;

    public bool HasAheadCommits => HasAhead(_info);

    public bool HasBehindCommits => HasBehind(_info);

    public bool HasUnknownStatus => IsStatusUnknown(_info);

    public bool IsUpstreamMissing => HasNoUpstream(_info);

    private static bool HasAhead(RepositoryInfo info) => info.CurrentBranchHasUpstream && info.AheadBy > 0;

    private static bool HasBehind(RepositoryInfo info) => info.CurrentBranchHasUpstream && info.BehindBy > 0;

    private static bool HasNoUpstream(RepositoryInfo info) =>
        !info.IsBare && !string.IsNullOrEmpty(info.CurrentBranch) && !info.CurrentBranchHasUpstream;

    private static bool IsStatusUnknown(RepositoryInfo info) =>
        !info.WasFound
        || string.IsNullOrEmpty(info.CurrentBranch)
        || (!info.IsBare && (info.LocalUntracked is null || info.LocalModified is null || info.LocalMissing is null
            || info.LocalAdded is null || info.LocalStaged is null || info.LocalRemoved is null))
        || (info.CurrentBranchHasUpstream && (info.AheadBy is null || info.BehindBy is null));

    public string[] Branches => _info.Branches ?? [];

    public string LocalUntracked => NullableIntToString(_info.LocalUntracked);

    public string LocalModified => NullableIntToString(_info.LocalModified);

    public string LocalMissing => NullableIntToString(_info.LocalMissing);

    public string LocalAdded => NullableIntToString(_info.LocalAdded);

    public string LocalStaged => NullableIntToString(_info.LocalStaged);

    public string LocalRemoved => NullableIntToString(_info.LocalRemoved);

    public string StashCount => NullableIntToString(_info.StashCount);

    public bool WasFound => _info.WasFound;

    public bool HasUnpushedChanges => _info.HasUnpushedChanges;

    public TagViewModel[] Tags { get; private set; }

    public override int GetHashCode()
    {
        return _info.SafePath.GetHashCode();
    }

    public IRepository Repository => _adapter;

    public RepositoryInfo RepositoryInfo => _info;

    public string Status
    {
        get
        {
            EnsureStatusCache();
            return _cachedRepositoryStatus!;
        }
    }

    public string BranchWithStatus
    {
        get
        {
            EnsureStatusCache();
            return _cachedRepositoryStatusWithBranch!;
        }
    }

    public bool IsSynchronizing
    {
        get => _isSynchronizing;
        set
        {
            _isSynchronizing = value;
            PropertyChanged?.Invoke(this, _nameArgs); // Name includes the activity icon
        }
    }

    private static readonly string[] _smallIntStrings = CreateSmallIntStrings();

    private static string[] CreateSmallIntStrings()
    {
        var strings = new string[100];
        for (var i = 0; i < strings.Length; i++)
        {
            strings[i] = i.ToString();
        }

        return strings;
    }

    private static string NullableIntToString(int? value)
    {
        if (!value.HasValue)
        {
            return string.Empty;
        }

        var v = value.GetValueOrDefault();
        return (uint)v < (uint)_smallIntStrings.Length ? _smallIntStrings[v] : v.ToString();
    }

    private static string SyncAppendix => "  \u2191\u2193"; // up and down arrows

    private void OnMonitoringChanged(string safePath, bool monitored)
    {
        if (string.Equals(safePath, _info.SafePath, StringComparison.OrdinalIgnoreCase))
        {
            PropertyChanged?.Invoke(this, _isMonitoredArgs);
        }
    }

    private void OnFavoriteChanged(string safePath, bool favorite)
    {
        if (string.Equals(safePath, _info.SafePath, StringComparison.OrdinalIgnoreCase))
        {
            PropertyChanged?.Invoke(this, _isFavoriteArgs);
        }
    }

    public void Dispose()
    {
        _monitoringEvents.MonitoringChanged -= OnMonitoringChanged;
        _favoriteService.FavoriteChanged -= OnFavoriteChanged;
    }
}
