namespace RepoM.Plugin.AzureDevOps.RepositoryFiltering;

using RepoM.Core.Plugin.RepositoryFiltering.Clause.Terms;
using RepoM.Core.Plugin.RepositoryFiltering;
using System;
using System.Linq;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin.Repository;
using RepoM.Plugin.AzureDevOps.Internal;

internal sealed class HasPullRequestsMatcher : IQueryMatcher
{
    private static readonly string[] _values =
        [
            "pr",
            "prs",
            "pullrequest",
            "pullrequests",
            "pull-request",
            "pull-requests",
        ];

    private readonly IAzureDevOpsPullRequestService _azureDevOpsPullRequestService;
    private readonly ILogger _logger;

    private readonly StringComparison _stringComparisonValue;

    public HasPullRequestsMatcher(IAzureDevOpsPullRequestService azureDevOpsPullRequestService, ILogger logger, bool ignoreCase)
    {
        _azureDevOpsPullRequestService = azureDevOpsPullRequestService ?? throw new ArgumentNullException(nameof(azureDevOpsPullRequestService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _stringComparisonValue = ignoreCase
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }

    public bool? IsMatch(in IRepository repository, in TermBase term)
    {
        if (term is not SimpleTerm st)
        {
            return null;
        }

        if (!"has".Equals(st.Term, StringComparison.Ordinal))
        {
            return null;
        }

        if (_values.Any(x => x.Equals(st.Value, _stringComparisonValue)))
        {
            return HasPullRequests(repository);
        }

        return null;
    }

    private bool HasPullRequests(in IRepository repository)
    {
        try
        {
            return _azureDevOpsPullRequestService.CountPullRequests(repository) > 0;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Could not determine if repository has pull requests. Return false");
            return false;
        }
    }
}