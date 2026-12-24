# Mcp

This module starts an MCP (Model Context Protocol) server that exposes repository information through MCP tools. AI assistants and other MCP clients can connect to query repository data such as branches, status, and remotes.

To use this module, make sure it is enabled in RepoM by opening the menu and navigate to 'Plugins'. After enabling or disabling a plugin, you should restart RepoM.

## Configuration

The configuration is stored in `%APPDATA%\RepoM\Module\McpPackage.json`. Edit it while RepoM is not running.

The following default configuration is used:

```json
{
  "Version": 1,
  "Settings": {
    "Port": 17823,
    "ApiKey": null
  }
}
```

### Properties

- `Port`: The port number on which the MCP server listens for HTTP connections. Defaults to 17823.
- `ApiKey`: An optional string required in the `X-Api-Key` HTTP header. If omitted or `null`, authentication is disabled and any local client can connect. Empty or whitespace-only keys are invalid.

Choose a strong, unique key. It is stored as plain text in the local configuration file, so do not commit it or share the file.

Previous versions could automatically generate an API key even though authentication was disabled. Existing configured keys are now enforced; add the key to your client or set `ApiKey` to `null` to disable authentication.

## Connecting to the MCP server

Once the plugin is enabled and RepoM is running, an MCP server will be available at `http://localhost:17823/mcp`. You can connect to this server using any MCP-compatible client.

### VS Code (GitHub Copilot)

With an API key configured, add the following to `.vscode/mcp.json`. Enter the same key when prompted:

```json
{
  "inputs": [
    {
      "type": "promptString",
      "id": "repom-api-key",
      "description": "RepoM MCP API key",
      "password": true
    }
  ],
  "servers": {
    "repom": {
      "type": "http",
      "url": "http://localhost:17823/mcp",
      "headers": {
        "X-Api-Key": "${input:repom-api-key}"
      }
    }
  }
}
```

If `ApiKey` is omitted or `null`, omit both `inputs` and `headers`.

## Available MCP tools

The following MCP tools are exposed by this plugin:

### list_repositories

Lists all tracked repositories. Optionally filter by name.

Parameters:

- `nameFilter` (optional): Filter to match repository names (case-insensitive, partial match).

### get_repository

Gets detailed information about a specific repository by its path. Returns branch information, remotes, tags, and detailed change status.

Parameters:

- `path` (required): The full file system path of the repository.

### find_repositories

Searches for repositories matching specific criteria such as branch, status, or remote URL.

Parameters:

- `branch` (optional): Filter by current branch name (case-insensitive, partial match).
- `hasLocalChanges` (optional): When true, only return repositories with local uncommitted changes.
- `isBehind` (optional): When true, only return repositories that are behind their remote.
- `hasUnpushedChanges` (optional): When true, only return repositories with unpushed commits or changes.
- `remoteUrl` (optional): Filter by remote URL (case-insensitive, partial match).
