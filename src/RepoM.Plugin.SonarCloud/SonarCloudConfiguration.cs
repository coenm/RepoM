namespace RepoM.Plugin.SonarCloud;

internal class SonarCloudConfiguration : ISonarCloudConfiguration
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("csharpsquid", "S1075", Justification = "SonarCloud URI is default value")]
    public SonarCloudConfiguration(string? url, string? pat)
    {
        PersonalAccessToken = pat;
        BaseUrl = url ?? "https://sonarcloud.io";
    }

    public string? PersonalAccessToken { get; }

    public string? BaseUrl { get; }
}