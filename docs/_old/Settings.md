# Settings

When RepoM starts for the first time, a configuration file wil be created. Most of the properties can be adjusted using the UI but, at this moment, one property must be altered manually.

To do this, make sure RepoM is not running.

Set `GitExecutablePath` in the RepoM configuration `appsettings.json` to use a
specific Git executable, for example `"GitExecutablePath": "C:\\Tools\\Git\\bin\\git.exe"`.
If it is null or empty, RepoM uses Git from PATH. A configured path must point
to an existing file; otherwise startup fails. Relative paths are resolved
against the working directory.

## Configuration<!-- include: DocsAppSettingsTests.AppSettingsJsonFileGeneration.verified.md -->

This is the default configuration.

```json
{
  "Theme": "Dark",
  "EnableAnimations": true,
  "SortKey": "",
  "SelectedQueryParser": "",
  "SelectedFilter": "",
  "AutoFetchMode": 0,
  "PruneOnFetch": false,
  "PreferredMenuSizes": {},
  "ReposRootDirectories": [],
  "GitExecutablePath": "",
  "MenuPrefetchHoverDelayMilliseconds": 0,
  "ContextMenuLoadingIndicatorDelayMilliseconds": 500,
  "Plugins": []
}
```
<!-- endInclude -->

Properties:<!-- include: DocsAppSettingsTests.AppSettingsDocumentationGeneration_AppSettings.verified.md -->

- `Theme`: Color theme: Dark, Light, or System to follow the Windows app theme. (optional, UI configured)
- `EnableAnimations`: Enables repository expansion and window appearance animations. (optional, UI configured)
- `SortKey`: The selected sorting strategy. Sorting strategies can be configured manually in `RepoM.Ordering.yaml`. (optional, UI configured)
- `SelectedQueryParser`: The selected query parser. Query parsers can be added by plugins. (optional, UI configured)
- `SelectedFilter`: The selected filtering strategy. Filtering strategies can be configured manually in `RepoM.Filtering.yaml`. (optional, UI configured)
- `AutoFetchMode`: The git fetching strategy. This determines how often RepoM will fetch from git. (optional, UI configured)
- `PruneOnFetch`: This option determines if RepoM should prune branches when fetching from git. (optional, UI configured)
- `PreferredMenuSizes`: Preferred menu sizes of the RepoM. Will be set when window is resized. (optional, UI configured)
- `ReposRootDirectories`: List of root directories where RepoM will search for git repositories. If null or empty, all fixed drives will be searched from the root. (optional, Manual configured)
- `GitExecutablePath`: Path to the Git executable. If null or empty, Git is resolved from PATH. A configured path must be an existing file. (optional, Manual configured)
- `MenuPrefetchHoverDelayMilliseconds`: Delay in milliseconds the mouse must hover over a repository before its context menu is prefetched
in the background. Set to 0 to start immediately or a negative value to disable hover prefetching. (optional, Manual configured)
- `ContextMenuLoadingIndicatorDelayMilliseconds`: Delay in milliseconds before showing the loading indicator while the root context menu is prepared.
Set to a negative value to keep the menu closed until it is ready without showing a loading indicator. (optional, Manual configured)
- `Plugins`: List of plugins. (optional, UI configured)<!-- endInclude -->
