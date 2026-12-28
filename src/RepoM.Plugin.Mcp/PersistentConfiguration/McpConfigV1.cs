namespace RepoM.Plugin.Mcp.PersistentConfiguration;

using RepoM.Core.Plugin;

/// <remarks>DO NOT CHANGE PROPERTYNAMES, TYPES, or VISIBILITIES</remarks>
/// <summary>Module configuration (version 1)</summary>
[ModuleConfiguration(VERSION)]
public class McpConfigV1
{
    internal const int VERSION = 1;

    /// <summary>
    /// The port number on which the MCP server listens for HTTP connections. Defaults to 17823.
    /// </summary>
    public int? Port { get; init; }

    /// <summary>
    /// Whether to expose the MCP endpoint. Defaults to true.
    /// </summary>
    public bool? EnableMcp { get; init; }

    /// <summary>
    /// Whether to expose the HTTP repository API. Defaults to true.
    /// </summary>
    public bool? EnableHttpApi { get; init; }

    /// <summary>
    /// Optional API key for authenticating MCP clients. When set, clients must include this key in the `X-Api-Key` request header.
    /// Omit this property or set it to null to allow access without authentication. Empty or whitespace-only keys are invalid.
    /// </summary>
    public string? ApiKey { get; init; }

    [ModuleConfigurationDefaultValueFactoryMethod]
    internal static McpConfigV1 CreateDefault()
    {
        return new McpConfigV1
        {
            Port = 17823,
            EnableMcp = true,
            EnableHttpApi = true,
            ApiKey = null,
        };
    }
}
