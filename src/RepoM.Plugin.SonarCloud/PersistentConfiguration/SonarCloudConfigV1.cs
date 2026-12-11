namespace RepoM.Plugin.SonarCloud.PersistentConfiguration;

using RepoM.Core.Plugin;

/// <remarks>DO NOT CHANGE PROPERTY NAMES, TYPES, or VISIBILITIES</remarks>
/// <summary>Module configuration (version 1)</summary>
[ModuleConfiguration(VERSION)]
public class SonarCloudConfigV1
{
    internal const int VERSION = 1;

    /// <summary>
    /// Personal Access Token to access SonarCloud.
    /// </summary>
    public string? PersonalAccessToken { get; init; }

    /// <summary>
    /// SonarCloud url. Most likely `https//sonarcloud.io`.
    /// </summary>
    public string? BaseUrl { get; init; }

    [ModuleConfigurationDefaultValueFactoryMethod]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S1075", Justification = "SonarCloud URI is default value")]
    internal static SonarCloudConfigV1 CreateDefault()
    {
        return new SonarCloudConfigV1
        {
            BaseUrl = "https://sonarcloud.io",
            PersonalAccessToken = null,
        };
    }
}