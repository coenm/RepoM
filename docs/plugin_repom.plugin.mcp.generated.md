# Mcp

This module starts an MCP (Model Context Protocol) server and a local HTTP JSON API that expose repository information such as branches, status, and remotes.

To use this module, make sure it is enabled in RepoM by opening the menu and navigate to 'Plugins'. After enabling or disabling a plugin, you should restart RepoM.

## Configuration

The configuration is stored in `%APPDATA%\RepoM\Module\McpPackage.json`. Edit it while RepoM is not running.

The following default configuration is used:

```json
{
  "Version": 1,
  "Settings": {
    "Port": 17823,
    "EnableMcp": true,
    "EnableHttpApi": true,
    "ApiKey": null
  }
}
```

### Properties

- `Port`: The port number on which the MCP server listens for HTTP connections. Defaults to 17823.
- `EnableMcp`: Enables the MCP endpoint at `/mcp`. Defaults to `true`.
- `EnableHttpApi`: Enables the HTTP repository API at `/api/v1/repositories/`. Defaults to `true`.
- `ApiKey`: An optional string required in the `X-Api-Key` HTTP header. If omitted or `null`, authentication is disabled and any local client can connect. Empty or whitespace-only keys are invalid.

Set either endpoint option to `false` to disable it independently. If both are `false`, the server does not start. If either option is omitted from an existing configuration, it defaults to `true`.

Choose a strong, unique key. It is stored as plain text in the local configuration file, so do not commit it or share the file.

Previous versions could automatically generate an API key even though authentication was disabled. Existing configured keys are now enforced; add the key to your client or set `ApiKey` to `null` to disable authentication.

## Connecting to the MCP server

Once the plugin is enabled and RepoM is running, an MCP server will be available at `http://localhost:17823/mcp`. You can connect to this server using any MCP-compatible client.

### VS Code (GitHub Copilot)

This workspace includes `.vscode/mcp.json` configured for the default port without an API key. With an API key configured, replace its contents with the following and enter the same key when prompted:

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

## HTTP API

The HTTP API listens on the same local port as the MCP server. If `ApiKey` is configured, send it in the `X-Api-Key` header.

### `GET /api/v1/repositories/`

Returns repositories as JSON, with tracked linked worktrees in each repository's `worktrees` array. Each worktree has its own name, path, branch, and status fields. The array is empty when there are no matching worktrees. If a worktree's primary repository is not tracked, the worktree is returned as a top-level entry.

Optional query parameters can be combined. All filters must match the same repository or worktree. A repository is returned if it or at least one of its worktrees matches; its `worktrees` array contains only matching worktrees:

- `nameFilter`: Case-insensitive, partial match on repository name.
- `branch`: Case-insensitive, partial match on current branch.
- `hasLocalChanges`, `isBehind`, `hasUnpushedChanges`: Filter by the corresponding boolean status.
- `remoteUrl`: Case-insensitive, partial match on remote URL.

Example: `http://localhost:17823/api/v1/repositories/?branch=main&hasLocalChanges=false`

### `GET /api/v1/repositories/by-path?path={path}`

Returns detailed JSON for the repository at the supplied file-system path, or `404 Not Found` if it is not tracked.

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

- `nameFilter` (optional): Filter by repository name (case-insensitive, partial match).
- `branch` (optional): Filter by current branch name (case-insensitive, partial match).
- `hasLocalChanges` (optional): When true, only return repositories with local uncommitted changes.
- `isBehind` (optional): When true, only return repositories that are behind their remote.
- `hasUnpushedChanges` (optional): When true, only return repositories with unpushed commits or changes.
- `remoteUrl` (optional): Filter by remote URL (case-insensitive, partial match).
