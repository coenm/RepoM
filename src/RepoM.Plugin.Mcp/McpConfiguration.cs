namespace RepoM.Plugin.Mcp;

internal interface IMcpConfiguration
{
    int Port { get; }

    bool EnableMcp { get; }

    bool EnableHttpApi { get; }

    string? ApiKey { get; }
}

internal class McpConfiguration : IMcpConfiguration
{
    public int Port { get; init; }

    public bool EnableMcp { get; init; } = true;

    public bool EnableHttpApi { get; init; } = true;

    public string? ApiKey { get; init; }
}
