namespace RepoM.UI.ViewModels;

using System;
using System.Collections.Generic;
using System.Linq;
using RepoM.Api.Git;

internal static class WorktreeFamilyProjection
{
    public static IReadOnlyList<RepositoryViewModel> Create(
        IReadOnlyCollection<RepositoryViewModel> repositories,
        Func<RepositoryViewModel, bool> matches,
        IComparer<RepositoryViewModel> comparer,
        bool isFiltering)
    {
        var children = repositories
            .Where(item => item.IsWorktree)
            .GroupBy(item => Normalize(item.WorktreePrimaryPath!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.OrderBy(item => item, comparer).ToArray(), StringComparer.OrdinalIgnoreCase);
        var result = new List<RepositoryViewModel>(repositories.Count);

        foreach (var parent in repositories.Where(item => !item.IsWorktree).OrderBy(item => item, comparer))
        {
            children.TryGetValue(Normalize(parent.Path), out var family);
            family ??= [];
            bool parentMatches = matches(parent);
            var matchingChildren = family.Where(matches).ToArray();
            if (!parentMatches && matchingChildren.Length == 0)
            {
                continue;
            }

            parent.IsFamilyFiltering = isFiltering;
            parent.IsContextOnly = !parentMatches;
            if (!isFiltering)
            {
                parent.ShowAllWorktrees = false;
            }

            result.Add(parent);
            if (isFiltering || parent.AreWorktreesExpanded)
            {
                result.AddRange(isFiltering && !parent.ShowAllWorktrees ? matchingChildren : family);
            }
        }

        return result;
    }

    private static string Normalize(string path) => path.TrimEnd('\\', '/');
}
