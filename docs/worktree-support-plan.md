# Git worktree support plan

## Goals and decisions

- Add an application setting that is disabled by default. When disabled, linked
  worktrees are hidden.
- Include a worktree only when both it and its accessible, non-ignored primary
  repository are within configured scan roots. Bare repositories may be parents.
- Use Git metadata to discover relationships; distinguish linked worktrees from
  submodules and other repositories with a `.git` file.
- Cache repositories, worktrees and their relationships for fast startup.
- Keep `repository.path` pointing to the selected checkout. Expose
  `repository.is_worktree`, `repository.root.path`, `repository.worktrees`, and
  a worktree count or indicator. For a primary repository, the root is itself.
  Worktrees can be enumerated with the existing `foreach@1` action.
- Existing actions operate on the selected checkout. Add navigation to the
  primary repository and other worktrees; creating, removing, locking and
  pruning worktrees are outside this initial scope.
- Preserve free-text matching on repository names and tags. Add `is:worktree`
  and `has:worktrees` for query parsers that support field-based queries.
- Sort families by their primary repository using the selected ordering; sort
  worktrees within each family using the same ordering.
- Show the primary whenever a worktree matches, even if the primary does not.
  `has:worktrees` shows matching parents and all eligible children by default.
- Display worktrees as indented rows within the existing interface, inspired by
  WorktreePreview. Provide separate controls for details and worktree expansion.
  Families start expanded, with their expansion state retained for the session.
- During filtering, provide a subtle per-parent toggle between matching children
  and all eligible children. The latter bypasses search, quick filters and
  configured filters, but never explicit ignores or scan-root restrictions.
  Restore the previous display state after filtering.

## Implementation phases

1. **Discovery and model:** identify Git common directories and primary
   repositories, including bare parents; enforce scan-root and ignore rules.
   Handle moved, missing, detached and inaccessible worktrees and normalize
   paths consistently. Monitor changes and reconcile families without removing
   valid cached data when discovery fails.
2. **Persistence and configuration:** extend snapshots compatibly and restore
   families before background refresh. Classify older cached entries before
   displaying them when worktrees are disabled. Expose the opt-in setting.
3. **Context and actions:** extend repository adapters and action-menu context;
   expose enumerable worktree metadata and implement navigation. Keep existing
   scripts and selected-checkout action semantics compatible.
4. **Filtering and ordering:** group before applying family-aware visibility;
   combine search, configured filters and quick filters correctly. Implement
   the special `has:worktrees` behavior and per-family visibility override.
5. **UI:** integrate real data, separate expansion controls, per-family filter
   toggle, navigation, accessibility and existing themes and animation settings.
   Preserve selection, keyboard navigation, virtualization and state on refresh.
6. **Validation and documentation:** cover discovery, roots and ignores, bare
   parents, snapshot compatibility, failure and refresh behavior, actions,
   context, filtering, sorting and UI interactions with focused tests and real
   Git worktrees. Update the settings, search and action-context documentation.

## Current progress

- Opt-in discovery, family resolution and snapshot persistence are connected to
  the application. Tests cover a real bare primary and linked worktree; bare Git
  commands use an explicit Git directory without changing Git safety settings.
- Family-aware sorting, search, separate expansion controls, navigation, and
  action-menu variables are implemented. Family expansion uses the same
  animation controller as the preview. Automated WPF tests exercise both themes;
  visual review and further end-to-end testing remain useful.
