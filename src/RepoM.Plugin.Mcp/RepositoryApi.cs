namespace RepoM.Plugin.Mcp;

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Store;
using RepoM.Plugin.Mcp.Tools;

internal static class RepositoryApi
{
    internal static void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/v1/repositories/", FindRepositories);
        app.MapGet("/api/v1/repositories/by-path", GetRepository);
    }

    private static IResult FindRepositories(
        [FromServices] IRepositoryStore repositoryStore,
        [FromQuery] string? nameFilter,
        [FromQuery] string? branch,
        [FromQuery] bool? hasLocalChanges,
        [FromQuery] bool? isBehind,
        [FromQuery] bool? hasUnpushedChanges,
        [FromQuery] string? remoteUrl)
    {
        var repositories = repositoryStore.Items.ToArray();
        var matches = RepositoryTools.FilterRepositories(
            repositories,
            nameFilter,
            branch,
            hasLocalChanges,
            isBehind,
            hasUnpushedChanges,
            remoteUrl).ToHashSet(ReferenceEqualityComparer.Instance);

        var primaryPaths = repositories
            .Where(r => r.WorktreePrimaryPath is null)
            .Select(r => NormalizePath(r.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var worktrees = repositories
            .Where(r => r.WorktreePrimaryPath is not null && primaryPaths.Contains(NormalizePath(r.WorktreePrimaryPath)))
            .GroupBy(r => NormalizePath(r.WorktreePrimaryPath!), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Where(matches.Contains).OrderBy(r => r.Name, StringComparer.Ordinal).ToArray(), StringComparer.OrdinalIgnoreCase);

        var result = repositories
            .Where(r => r.WorktreePrimaryPath is null || !primaryPaths.Contains(NormalizePath(r.WorktreePrimaryPath)))
            .Select(r => (Repository: r, Worktrees: worktrees.GetValueOrDefault(NormalizePath(r.Path)) ?? []))
            .Where(family => matches.Contains(family.Repository) || family.Worktrees.Length > 0)
            .OrderBy(family => family.Repository.Name, StringComparer.Ordinal)
            .Select(family => RepositoryApiResponse.FromRepositoryInfo(family.Repository, family.Worktrees))
            .ToArray();
        return Results.Ok(result);
    }

    private static IResult GetRepository(
        [FromServices] IRepositoryStore repositoryStore,
        [FromQuery] string path)
    {
        var repository = RepositoryTools.GetRepository(repositoryStore, path);
        return repository is null
            ? Results.NotFound()
            : Results.Ok(repository);
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/').TrimEnd('/');
}

/// <summary>Represents a repository and its matching linked worktrees.</summary>
internal sealed record RepositoryApiResponse(
    string Name,
    string Path,
    string CurrentBranch,
    bool HasLocalChanges,
    bool HasUnpushedChanges,
    bool IsBehind,
    IReadOnlyList<RepositoryDto> Worktrees)
{
    internal static RepositoryApiResponse FromRepositoryInfo(RepositoryInfo repository, IEnumerable<RepositoryInfo> worktrees) =>
        new(repository.Name, repository.Path, repository.CurrentBranch, repository.HasLocalChanges,
            repository.HasUnpushedChanges, repository.IsBehind, worktrees.Select(RepositoryDto.FromRepositoryInfo).ToArray());
}
