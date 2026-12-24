namespace RepoM.UI.RepositoryFiltering.QueryMatchers;

using System;
using JetBrains.Annotations;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryFiltering;
using RepoM.Core.Plugin.RepositoryFiltering.Clause.Terms;

[UsedImplicitly]
public sealed class WorktreeMatcher : IQueryMatcher
{
    public bool? IsMatch(in IRepository repository, in TermBase term)
    {
        if (term is not SimpleTerm query)
        {
            return null;
        }

        if (query.Term.Equals("is", StringComparison.Ordinal) && query.Value.Equals("worktree", StringComparison.Ordinal))
        {
            return repository.IsWorktree;
        }

        if (query.Term.Equals("has", StringComparison.Ordinal) && query.Value.Equals("worktrees", StringComparison.Ordinal))
        {
            return repository.HasWorktrees || (repository.IsWorktree && repository.WorktreePaths.Count > 0);
        }

        return null;
    }
}
