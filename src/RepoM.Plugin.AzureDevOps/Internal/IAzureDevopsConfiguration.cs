namespace RepoM.Plugin.AzureDevOps.Internal;

using System;

internal interface IAzureDevopsConfiguration
{
    string? AzureDevOpsPersonalAccessToken { get; }

    Uri? AzureDevOpsBaseUrl { get; }

    string? DefaultProjectId { get; }

    TimeSpan IntervalUpdatePullRequests { get; }

    TimeSpan IntervalUpdateProjects { get; }

    bool RefreshOnShow { get; }
}