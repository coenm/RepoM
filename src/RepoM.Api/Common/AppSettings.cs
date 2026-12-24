namespace RepoM.Api.Common;

using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using RepoM.Api.Git.AutoFetch;

/// <summary>
/// RepoM application settings. Most of them are configurable in the UI but not all.
/// </summary>
public sealed class AppSettings
{
    /// <summary>
    /// Color theme: Dark, Light, or System to follow the Windows app theme.
    /// </summary>
    [UiConfigured]
    [JsonConverter(typeof(StringEnumConverter))]
    public AppTheme Theme { get; set; } = AppTheme.Dark;

    /// <summary>
    /// Enables repository expansion and window appearance animations.
    /// </summary>
    [UiConfigured]
    public bool EnableAnimations { get; set; } = true;

    /// <summary>
    /// Discovers and displays Git worktrees. Changes take effect after restarting RepoM.
    /// </summary>
    [ManualConfigured]
    public bool EnableWorktrees { get; set; }

    /// <summary>
    /// The selected sorting strategy. Sorting strategies can be configured manually in `RepoM.Ordering.yaml`.
    /// </summary>
    [UiConfigured]
    public string SortKey { get; set; } = string.Empty;

    /// <summary>
    /// The selected query parser. Query parsers can be added by plugins.
    /// </summary>
    [UiConfigured]
    public string SelectedQueryParser { get; set; } = string.Empty;

    /// <summary>
    /// The selected filtering strategy. Filtering strategies can be configured manually in `RepoM.Filtering.yaml`.
    /// </summary>
    [UiConfigured]
    public string SelectedFilter { get; set; } = string.Empty;

    /// <summary>
    /// The git fetching strategy. This determines how often RepoM will fetch from git.
    /// </summary>
    [UiConfigured]
    public AutoFetchMode AutoFetchMode { get; set; } = AutoFetchMode.Off;

    /// <summary>
    /// This option determines if RepoM should prune branches when fetching from git.
    /// </summary>
    [UiConfigured]
    public bool PruneOnFetch { get; set; }

    /// <summary>
    /// Preferred menu sizes of the RepoM. Will be set when window is resized.
    /// </summary>
    [UiConfigured]
    public Dictionary<string, Size> PreferredMenuSizes { get; set; } = new();

    /// <summary>
    /// List of root directories where RepoM will search for git repositories. If null or empty, all fixed drives will be searched from the root.
    /// </summary>
    [ManualConfigured]
    public List<string> ReposRootDirectories { get; set; } = new();

    /// <summary>
    /// Path to the Git executable. If null or empty, Git is resolved from PATH. A configured path must be an existing file.
    /// </summary>
    [ManualConfigured]
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
    public string GitExecutablePath { get; set; } = string.Empty;

    /// <summary>
    /// Delay in milliseconds the mouse must hover over a repository before its context menu is prefetched
    /// in the background. Set to 0 to start immediately or a negative value to disable hover prefetching.
    /// </summary>
    [ManualConfigured]
    public int MenuPrefetchHoverDelayMilliseconds { get; set; } = 0;

    /// <summary>
    /// Delay in milliseconds before showing the loading indicator while the root context menu is prepared.
    /// Set to a negative value to keep the menu closed until it is ready without showing a loading indicator.
    /// </summary>
    [ManualConfigured]
    public int ContextMenuLoadingIndicatorDelayMilliseconds { get; set; } = 500;

    /// <summary>
    /// List of plugins.
    /// </summary>
    [UiConfigured]
    public List<PluginOptions> Plugins { get; set; } = new();

    public static AppSettings Default => new()
        {
            AutoFetchMode = AutoFetchMode.Off,
            PruneOnFetch = false,
            ReposRootDirectories = new(),
            MenuPrefetchHoverDelayMilliseconds = 0,
            ContextMenuLoadingIndicatorDelayMilliseconds = 500,
            Plugins = [],
            PreferredMenuSizes = new(),
        };
}

public enum AppTheme
{
    Dark,
    Light,
    System,
}

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class UiConfiguredAttribute : Attribute { }

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
public sealed class ManualConfiguredAttribute : Attribute { }

public class Size
{
    public double Height { get; init; }

    public double Width { get; init; }
}

public class PluginOptions
{
    public string Name { get; init; } = string.Empty;

    public string DllName { get; init; } = string.Empty;

    public bool Enabled { get; init; } = false;
}