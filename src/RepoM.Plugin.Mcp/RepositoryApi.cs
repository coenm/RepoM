namespace RepoM.Plugin.Mcp;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using RepoM.Core.Repositories.Store;
using RepoM.Plugin.Mcp.Tools;

internal static class RepositoryApi
{
    internal static void MapEndpoints(WebApplication app)
    {
        app.MapGet("/api/repositories", FindRepositories);
        app.MapGet("/api/repositories/by-path", GetRepository);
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
        return Results.Ok(RepositoryTools.FindRepositories(
            repositoryStore,
            nameFilter,
            branch,
            hasLocalChanges,
            isBehind,
            hasUnpushedChanges,
            remoteUrl));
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
}
