# `repository`

Provides action menu functions and variables for the current repository through `repository`.

This module contains the following methods, variables and/or constants:

- [`repository.branch`](#branch)
- [`repository.branches`](#branches)
- [`repository.has_local_changes`](#has_local_changes)
- [`repository.is_bare`](#is_bare)
- [`repository.is_worktree`](#is_worktree)
- [`repository.linux_path`](#linux_path)
- [`repository.local_branches`](#local_branches)
- [`repository.location`](#location)
- [`repository.name`](#name)
- [`repository.path`](#path)
- [`repository.remotes`](#remotes)
- [`repository.root`](#root)
- [`repository.windows_path`](#windows_path)
- [`repository.worktree_count`](#worktree_count)
- [`repository.worktrees`](#worktrees)

## branch

`repository.branch`

Gets the current branch of the repository

### Returns

The name of the current branch.

## branches

`repository.branches`

Gets the current branch of the repository

### Returns

The name of the current branch.

## has_local_changes

`repository.has_local_changes`

Gets if there are local changes

### Returns

true when there are local changes, false otherwise.

### Example
      
#### Usage


```
repository.has_local_changes
```


## is_bare

`repository.is_bare`

Gets the information if the repository is a bare repository.

### Returns

If the repository is cloned as bare repository.

### Example
      
#### Usage


```
repository.is_bare
```


## is_worktree

`repository.is_worktree`

True when the selected checkout is a linked worktree.

## linux_path

`repository.linux_path`

Gets the path of the repository in linux style (i.e. use `\`). The path does NOT end with a backslash.

### Returns

The backslash based path of the repository without the last backslash.

## local_branches

`repository.local_branches`

Gets the local branches

### Returns

All local branches.

## location

`repository.location`

Gets the Location of the repository.

### Returns

The path of the repository.

## name

`repository.name`

Gets the name of the repository.

### Returns

The name of the repository.

### Example
      
#### Usage


```
repository.name
```


## path

`repository.path`

Gets the path of the repository. The path is windows or linux based (depending on the running OS) and does NOT end with a (back)slash.

### Returns

The repository path.

## remotes

`repository.remotes`

Gets the remotes.

### Returns

Remotes.

## root

`repository.root.path` is the primary repository's path. For a primary repository, it is its own path.

## worktree_count

`repository.worktree_count` is the number of eligible linked worktrees in the family.

## worktrees

`repository.worktrees` is an enumerable of eligible linked worktrees. Each entry has `name` and `path` properties and can be used with `foreach@1`.

## windows_path

`repository.windows_path`

Gets the path of the repository in windows style (i.e. use `/`). The path does NOT end with a slash.

### Returns

The path of the repository.
