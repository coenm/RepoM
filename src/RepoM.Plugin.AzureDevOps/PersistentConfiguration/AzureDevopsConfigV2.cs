namespace RepoM.Plugin.AzureDevOps.PersistentConfiguration;

using System;
using RepoM.Core.Plugin;

/// <summary>Module configuration (version 2)</summary>
[ModuleConfiguration(VERSION)]
public class AzureDevopsConfigV2
{
    internal const int VERSION = 2;

    /// <summary>
    /// Personal access token (PAT) to access Azure Devops. The PAT should be granted access to read and write pull requests.
    /// To create a PAT, goto `https://dev.azure.com/[my-organisation]/_usersSettings/tokens`.
    /// </summary>
    public string? PersonalAccessToken { get; init; }

    /// <summary>The base url of azure devops for your organisation (i.e. `https://dev.azure.com/[my-organisation]/`).</summary>
    public string? BaseUrl { get; init; }

    /// <summary>Default project for pull request actions. RepoM also refreshes this project's repositories and open pull requests at startup for the `has:pr` and `has:prs` filters.</summary>
    public string? DefaultProjectId { get; init; }

    /// <summary>Time between refreshes of open pull requests. Defaults to four minutes.</summary>
    public TimeSpan IntervalUpdatePullRequests { get; init; } = TimeSpan.FromMinutes(4);

    /// <summary>Time between refreshes of Azure DevOps projects. Defaults to ten minutes.</summary>
    public TimeSpan IntervalUpdateProjects { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Refresh Azure DevOps repositories and open pull requests when the window becomes visible. Defaults to false.</summary>
    public bool RefreshOnShow { get; init; }

    [ModuleConfigurationDefaultValueFactoryMethod]
    internal static AzureDevopsConfigV2 CreateDefault() => new();
}
