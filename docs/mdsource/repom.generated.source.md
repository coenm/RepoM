# RepoM Core Repository Actions

The following actions are part of the core of RepoM and can always be used in your RepositoryActions.

- [`browse-repository@1`](#browse-repository1)
- [`command@1`](#command1)
- [`executable@1`](#executable1)
- [`folder@1`](#folder1)
- [`foreach@1`](#foreach1)
- [`git-checkout@1`](#git-checkout1)
- [`git-fetch@1`](#git-fetch1)
- [`git-pull@1`](#git-pull1)
- [`git-push@1`](#git-push1)
- [`ignore-repository@1`](#ignore-repository1)
- [`just-text@1`](#just-text1)
- [`pin-repository@1`](#pin-repository1)
- [`separator@1`](#separator1)
- [`url@1`](#url1)

## browse-repository@1

Action to open the default webbrowser and go to the origin remote webinterface. When multiple remotes are available a sub menu is created for each remote.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `first-only`: Single menu for the first remote. ([Predicate](repository_action_types.md#predicate), optional, defaults to `false`)

### Example

snippet: browse-repository@1-scenario01


## command@1

Action to excute a command (related to the repository)

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `command`: The command to execute. ([Text](repository_action_types.md#text))
- `arguments`: Arguments for the command. ([Text](repository_action_types.md#text), optional)

### Example

snippet: command@1-scenario01


## executable@1

Action to excute an application with additional arguments. This action is almost identical to the `command@1` action. When no existing executables are provided, the action will not show.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `executable`: The executable. ([Text](repository_action_types.md#text))
- `arguments`: Arguments for the executable. ([Text](repository_action_types.md#text), optional)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)

### Example

snippet: executable@1-scenario01


## folder@1

Action to create a folder (sub menu) in the context menu of the repository allowing you to order actions.

Properties:

- `actions`: List of actions. ([ActionMenu](repository_action_types.md#actions), optional)
- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)
- `is-deferred`: Whether the folder is deferred. ([Predicate](repository_action_types.md#predicate), optional, defaults to `false`)

### Example

snippet: folder@1-scenario01


## foreach@1

Action to create repeated actions based on a variable.

Properties:

- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)
- `iteration-context`: Additional context added for each iteration. ([Context](repository_action_types.md#context), optional)
- `enumerable`: The list of items to enumerate on. (Variable)
- `variable`: The name of the variable to access to current enumeration of the  items. For each iteration, the variable `{var.name}` has the value of the current iteration. (string?)
- `skip`: Predicate to skip the current item. ([Predicate](repository_action_types.md#predicate), optional, defaults to `false`)
- `actions`: List of repeated actions. ([ActionMenu](repository_action_types.md#actions))

### Example

snippet: foreach@1-scenario01

snippet: foreach@1-scenario02


## git-checkout@1

This action will create a menu and sub menus with all local and remote branches for an easy checkout.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `Checkout`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)

### Example

snippet: git-checkout@1-scenario01


## git-fetch@1

Action to execute a `git fetch` command.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `Fetch`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)

### Example

snippet: git-fetch@1-scenario01


## git-pull@1

Action to execute a `git pull` command.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `Pull`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)

### Example

snippet: git-pull@1-scenario01


## git-push@1

Action to execute a `git push` command.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `Push`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)

### Example

snippet: git-push@1-scenario01


## ignore-repository@1

Action to ignore the current repository. This repository will be added to the list of ignored repositories and will never show in RepoM.
To undo this action, clear all ignored repositories or manually edit the ignored repositories file (when RepoM is not running).

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `Ignore`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)

### Example

snippet: ignore-repository@1-scenario01


## just-text@1

Textual action to display some text in the action menu.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `enabled`: Show the menu as enabled (clickable) or disabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)

### Example

snippet: just-text@1-scenario01


## pin-repository@1

Action to pin (or unpin) the current repository. Pinning is not persistent and all pinned repositories will be cleared when RepoM exits.
Pinning a repository allowed custom filtering, ordering and searching.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional, defaults to `(Un)Pin repository`)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)
- `mode`: The pin mode. Should be `toggle`, `pin`, or `un-pin`. Default value is `toggle`. 

### Example

snippet: pin-repository@1-scenario01


## separator@1

Creates a visual separator in the action menu.

Properties:

- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)

### Example

snippet: separator@1-scenario01


## url@1

Action to open the url in the default browser.

Properties:

- `name`: Name of the menu item. ([Text](repository_action_types.md#text), optional)
- `url`: The URL to browse to. ([Text](repository_action_types.md#text), optional)
- `active`: Whether the menu item is enabled. ([Predicate](repository_action_types.md#predicate), optional, defaults to `true`)
- `context`: The context in which the action is available. ([Context](repository_action_types.md#context), optional)

### Example

snippet: url@1-scenario01

