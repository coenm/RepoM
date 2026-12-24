namespace RepoM.StartupPlugin.Demo;

using System;
using System.Collections.Generic;
using RepoM.Core.Repositories.Model;

[System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S1075", Justification = "Demo purposes")]
[System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S107", Justification = "Demo purposes")]
internal static class DemoRepositories
{
    internal const string PRIMARY_SAFE_PATH = "C:/RepoM-Demo/RepoM";

    internal static IReadOnlyList<RepositoryInfo> Create()
    {
        return [
            CreateRepository("RepoM", "feature/demo", ["desktop", "C#", ], ahead: 2, behind: 1, modified: 3,
                worktreePaths: [@"C:\RepoM-Demo\RepoM-worktrees\feature-api", @"C:\RepoM-Demo\RepoM-worktrees\fix-cache", ]),
            CreateRepository("RepoM - feature/api", "feature/api", ["desktop", "C#", ], ahead: 1, modified: 1,
                path: @"C:\RepoM-Demo\RepoM-worktrees\feature-api", worktreePrimaryPath: @"C:\RepoM-Demo\RepoM"),
            CreateRepository("RepoM - fix/cache", "fix/cache", ["desktop", ], behind: 1,
                path: @"C:\RepoM-Demo\RepoM-worktrees\fix-cache", worktreePrimaryPath: @"C:\RepoM-Demo\RepoM"),
            CreateRepository("Documentation", "docs/screenshots", ["documentation", ], behind: 3),
            CreateRepository("WebShop", "main", ["web", "services", ]),
            CreateRepository("Experiments", "feature/new-idea", ["personal", ], upstream: false, modified: 1),
            new RepositoryInfo
            {
                Name = "Archived repository",
                Path = @"C:\RepoM-Demo\Archive",
                SafePath = "C:/RepoM-Demo/Archive",
                CurrentBranch = "main",
                WasFound = false,
                LastSeen = DateTimeOffset.UnixEpoch,
                LastUpdated = DateTimeOffset.UnixEpoch,
            },
        ];
    }

    private static RepositoryInfo CreateRepository(string name, string branch, string[] tags,
        int ahead = 0, int behind = 0, int modified = 0, bool upstream = true, string? path = null,
        string? worktreePrimaryPath = null, string[]? worktreePaths = null)
    {
        path ??= $@"C:\RepoM-Demo\{name}";
        return new RepositoryInfo
        {
            Name = name,
            Path = path,
            SafePath = path.Replace('\\', '/'),
            WindowsPath = path,
            LinuxPath = path.Replace('\\', '/'),
            CurrentBranch = branch,
            CurrentBranchHasUpstream = upstream,
            Branches = branch == "main" ? ["main", "develop", ] : ["main", branch, ],
            LocalBranches = branch == "main" ? ["main", "develop", ] : ["main", branch, ],
            Tags = tags,
            WorktreePrimaryPath = worktreePrimaryPath,
            WorktreePaths = worktreePaths ?? [],
            AheadBy = ahead,
            BehindBy = behind,
            LocalModified = modified,
            LocalUntracked = 0,
            LocalAdded = 0,
            LocalStaged = 0,
            LocalMissing = 0,
            LocalRemoved = 0,
            StashCount = 0,
            LastSeen = DateTimeOffset.UnixEpoch,
            LastUpdated = DateTimeOffset.UnixEpoch,
        };
    }
}

