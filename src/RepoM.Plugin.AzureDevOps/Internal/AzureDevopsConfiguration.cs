namespace RepoM.Plugin.AzureDevOps.Internal;

using System;
using RepoM.Plugin.AzureDevOps.PersistentConfiguration;

internal class AzureDevopsConfiguration : IAzureDevopsConfiguration
{
    public AzureDevopsConfiguration(AzureDevopsConfigV2 config)
    {
        AzureDevOpsPersonalAccessToken = config.PersonalAccessToken;
        DefaultProjectId = config.DefaultProjectId;
        RefreshOnShow = config.RefreshOnShow;
        IntervalUpdatePullRequests = ValidateInterval(config.IntervalUpdatePullRequests, nameof(config.IntervalUpdatePullRequests));
        IntervalUpdateProjects = ValidateInterval(config.IntervalUpdateProjects, nameof(config.IntervalUpdateProjects));

        try
        {
            AzureDevOpsBaseUrl = config.BaseUrl != null ? new Uri(config.BaseUrl) : null;
        }
        catch (Exception)
        {
            AzureDevOpsBaseUrl = null;
        }
    }

    public string? AzureDevOpsPersonalAccessToken { get; }

    public Uri? AzureDevOpsBaseUrl { get; }

    public string? DefaultProjectId { get; }

    public TimeSpan IntervalUpdatePullRequests { get; }

    public TimeSpan IntervalUpdateProjects { get; }

    public bool RefreshOnShow { get; }

    private static TimeSpan ValidateInterval(TimeSpan interval, string setting)
    {
        if (interval.TotalMilliseconds is < 1 or > uint.MaxValue - 1)
        {
            throw new ArgumentOutOfRangeException(setting, interval, "The refresh interval must be between 1 and 4294967294 milliseconds.");
        }

        return interval;
    }
}