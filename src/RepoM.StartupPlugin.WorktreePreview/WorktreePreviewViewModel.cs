namespace RepoM.StartupPlugin.WorktreePreview;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

public sealed class WorktreePreviewViewModel : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs _enableAnimationsChangedArgs = new(nameof(EnableAnimations));
    private static readonly PropertyChangedEventArgs _filterChangedArgs = new(nameof(Filter));
    private static readonly PropertyChangedEventArgs _isEmptyChangedArgs = new(nameof(IsEmpty));

    private string _filter = string.Empty;
    private bool _enableAnimations = true;

    [SuppressMessage("Performance", "CA1861:Avoid constant arrays as arguments", Justification = "Each preview owns its mutable tag arrays.")]
    public WorktreePreviewViewModel()
    {
        // XamlWriter needs public collection types for bound tag lists, not compiler-generated read-only arrays.
        Families =
        [
            new(new("RepoM", "main", @"C:\dev\RepoM", "\u21910 \u21930  |  ~2", isFavorite: true) { Tags = CreateTags("github", "csharp", "work"), },
            [
                new("feature-login", "feature/login", @"C:\dev\RepoM.worktrees\feature-login", "\u21912 \u21930  |  +1 ~3", isWorktree: true) { Tags = CreateTags("csharp", "authentication"), },
                new("hotfix", "hotfix/crash", @"C:\dev\RepoM.worktrees\hotfix", "\u21910 \u21931", isWorktree: true, isFavorite: true) { Tags = CreateTags("csharp", "urgent"), },
            ]),
            new(new("Payments.Api", "develop", @"C:\dev\Payments.Api", "\u21910 \u21930") { Tags = CreateTags("work", "backend"), },
            [
                new("retry-policy", "feature/retry-policy", @"C:\dev\Payments.worktrees\retry-policy", "\u21911 \u21930  |  ~4", isWorktree: true) { Tags = CreateTags("backend", "resilience"), },
                new("release", "release/2.4", @"C:\dev\Payments.worktrees\release", "\u21910 \u21930", isWorktree: true) { Tags = CreateTags("backend", "release"), },
            ]),
            new(new("Toolbox", "main", @"C:\dev\Toolbox", "\u21910 \u21930") { Tags = CreateTags("personal", "tools"), }, []),
        ];

        foreach (WorktreePreviewFamily family in Families)
        {
            family.Primary.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(WorktreePreviewEntry.DisplayMode))
                {
                    Refresh();
                }
            };
        }

        Refresh();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<WorktreePreviewFamily> Families { get; }

    public ObservableCollection<WorktreePreviewEntry> VisibleEntries { get; } = [];

    public bool IsEmpty => VisibleEntries.Count == 0;

    public bool EnableAnimations
    {
        get => _enableAnimations;
        set
        {
            if (_enableAnimations == value)
            {
                return;
            }

            _enableAnimations = value;
            PropertyChanged?.Invoke(this, _enableAnimationsChangedArgs);
        }
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (_filter == value)
            {
                return;
            }

            _filter = value;
            Refresh();
            PropertyChanged?.Invoke(this, _filterChangedArgs);
        }
    }

    private void Refresh()
    {
        var query = Filter.Trim();
        var isFiltering = query.Length > 0;
        var entries = new List<WorktreePreviewEntry>();
        foreach (WorktreePreviewFamily family in Families)
        {
            RefreshFamily(family, query, isFiltering, entries);
        }

        // Keep surviving rows selected and focused when their children are shown or hidden.
        UpdateVisibleEntries(entries);

        PropertyChanged?.Invoke(this, _isEmptyChangedArgs);
    }

    private void UpdateVisibleEntries(List<WorktreePreviewEntry> entries)
    {
        for (var index = VisibleEntries.Count - 1; index >= 0; index--)
        {
            if (!entries.Contains(VisibleEntries[index]))
            {
                VisibleEntries.RemoveAt(index);
            }
        }

        for (var index = 0; index < entries.Count; index++)
        {
            if (index >= VisibleEntries.Count || VisibleEntries[index] != entries[index])
            {
                VisibleEntries.Insert(index, entries[index]);
            }
        }
    }

    private static void RefreshFamily(WorktreePreviewFamily family, string query, bool isFiltering, List<WorktreePreviewEntry> entries)
    {
        WorktreePreviewEntry[] children = family.Worktrees.Where(entry => entry.Matches(query)).ToArray();
        var primaryMatches = family.Primary.Matches(query);
        family.Primary.SetFilterState(isFiltering, !primaryMatches && children.Length > 0, children.Length > 0);
        foreach (WorktreePreviewEntry worktree in family.Worktrees)
        {
            worktree.SetFilterState(isFiltering, false, false);
        }

        if (!primaryMatches && children.Length == 0)
        {
            return;
        }

        entries.Add(family.Primary);
        if (family.Primary.AreWorktreesVisible)
        {
            entries.AddRange(children);
        }
    }

    private static string[] CreateTags(params string[] tags)
    {
        return tags;
    }
}

public sealed class WorktreePreviewFamily
{
    public WorktreePreviewFamily(WorktreePreviewEntry primary, IReadOnlyList<WorktreePreviewEntry> worktrees)
    {
        Primary = primary;
        Worktrees = worktrees;
        Primary.WorktreeCount = worktrees.Count;
        Primary.DisplayMode = worktrees.Count > 0
            ? WorktreePreviewDisplayMode.ExtendedWithWorktrees
            : WorktreePreviewDisplayMode.Extended;
    }

    public WorktreePreviewEntry Primary { get; }

    public IReadOnlyList<WorktreePreviewEntry> Worktrees { get; }
}

public enum WorktreePreviewDisplayMode
{
    Minimal,
    Extended,
    ExtendedWithWorktrees,
}

public sealed class WorktreePreviewEntry : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs _displayModeChangedArgs = new(nameof(DisplayMode));
    private static readonly PropertyChangedEventArgs _isFavoriteChangedArgs = new(nameof(IsFavorite));
    private static readonly PropertyChangedEventArgs _isContextOnlyChangedArgs = new(nameof(IsContextOnly));
    private static readonly PropertyChangedEventArgs _canChangeDisplayModeChangedArgs = new(nameof(CanChangeDisplayMode));
    private static readonly PropertyChangedEventArgs _displayedModeChangedArgs = new(nameof(DisplayedMode));
    private static readonly PropertyChangedEventArgs _areDetailsVisibleChangedArgs = new(nameof(AreDetailsVisible));
    private static readonly PropertyChangedEventArgs _areWorktreesVisibleChangedArgs = new(nameof(AreWorktreesVisible));

    private WorktreePreviewDisplayMode _displayMode = WorktreePreviewDisplayMode.Extended;
    private bool _isFavorite;
    private bool _isFiltering;
    private bool _hasMatchingChildren;
    private bool _isContextOnly;

    public WorktreePreviewEntry(string name, string branch, string path, string status, bool isWorktree = false, bool isFavorite = false)
    {
        Name = name;
        Branch = branch;
        Path = path;
        Status = status;
        IsWorktree = isWorktree;
        _isFavorite = isFavorite;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }

    public string Branch { get; }

    public string Path { get; }

    public string Status { get; }

    public IReadOnlyList<string> Tags { get; init; } = [];

    public bool IsWorktree { get; }

    public int WorktreeCount { get; internal set; }

    public bool HasWorktrees => WorktreeCount > 0;

    public bool IsContextOnly => _isContextOnly;

    public bool CanChangeDisplayMode => !_isFiltering;

    public WorktreePreviewDisplayMode DisplayedMode => _isFiltering ? FilteredMode : DisplayMode;

    public bool AreDetailsVisible => DisplayedMode != WorktreePreviewDisplayMode.Minimal;

    public bool AreWorktreesVisible => DisplayedMode == WorktreePreviewDisplayMode.ExtendedWithWorktrees;

    public WorktreePreviewDisplayMode DisplayMode
    {
        get => _displayMode;
        set
        {
            if (!Enum.IsDefined(value) || (value == WorktreePreviewDisplayMode.ExtendedWithWorktrees && !HasWorktrees))
            {
                throw new ArgumentOutOfRangeException(nameof(DisplayMode), value, @"The display mode must be supported by this entry.");
            }

            if (_displayMode == value)
            {
                return;
            }

            _displayMode = value;
            OnPropertyChanged(_displayModeChangedArgs);
            NotifyDisplayedMode();
        }
    }

    public void CycleDisplayMode()
    {
        if (!CanChangeDisplayMode)
        {
            return;
        }

        DisplayMode = DisplayMode switch
        {
            WorktreePreviewDisplayMode.Minimal => WorktreePreviewDisplayMode.Extended,
            WorktreePreviewDisplayMode.Extended when HasWorktrees => WorktreePreviewDisplayMode.ExtendedWithWorktrees,
            _ => WorktreePreviewDisplayMode.Minimal,
        };
    }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
            {
                return;
            }

            _isFavorite = value;
            OnPropertyChanged(_isFavoriteChangedArgs);
        }
    }

    private WorktreePreviewDisplayMode FilteredMode =>
        HasWorktrees && _hasMatchingChildren
            ? WorktreePreviewDisplayMode.ExtendedWithWorktrees
            : WorktreePreviewDisplayMode.Extended;

    internal bool Matches(string query)
    {
        return Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Branch.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Path.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Tags.Any(tag => tag.Equals(query, StringComparison.OrdinalIgnoreCase));
    }

    internal void SetFilterState(bool isFiltering, bool isContextOnly, bool hasMatchingChildren)
    {
        _isFiltering = isFiltering;
        _isContextOnly = isContextOnly;
        _hasMatchingChildren = hasMatchingChildren;
        OnPropertyChanged(_isContextOnlyChangedArgs);
        OnPropertyChanged(_canChangeDisplayModeChangedArgs);
        NotifyDisplayedMode();
    }

    private void NotifyDisplayedMode()
    {
        OnPropertyChanged(_displayedModeChangedArgs);
        OnPropertyChanged(_areDetailsVisibleChangedArgs);
        OnPropertyChanged(_areWorktreesVisibleChangedArgs);
    }

    private void OnPropertyChanged(PropertyChangedEventArgs args)
    {
        PropertyChanged?.Invoke(this, args);
    }
}
