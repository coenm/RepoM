namespace RepoM.Plugin.Mcp.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Store;
using Xunit;

public class RepositoryApiTests
{
    [Fact]
    public async Task Api_ShouldFindAndGetRepositories()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var repository = new RepositoryInfo
        {
            Name = "RepoA",
            Path = "C:/repos/RepoA",
            SafePath = "c:/repos/repoa",
            CurrentBranch = "main",
            Remotes = [new Remote("origin", "https://github.com/user/RepoA.git"),],
        };
        var store = A.Fake<IRepositoryStore>();
        A.CallTo(() => store.Items).Returns([repository]);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = McpModule.BuildApplication(builder, store, new McpConfiguration());
        await app.StartAsync(cancellationToken);
        using var client = app.GetTestClient();

        using HttpResponseMessage matches = await client.GetAsync(
            "/api/v1/repositories/?nameFilter=repo&branch=mai", cancellationToken);
        using HttpResponseMessage details = await client.GetAsync(
            $"/api/v1/repositories/by-path?path={Uri.EscapeDataString(repository.Path)}", cancellationToken);
        using HttpResponseMessage missing = await client.GetAsync(
            "/api/v1/repositories/by-path?path=C%3A%2Fmissing", cancellationToken);
        using HttpResponseMessage oldList = await client.GetAsync("/api/repositories", cancellationToken);
        using HttpResponseMessage oldDetails = await client.GetAsync(
            $"/api/repositories/by-path?path={Uri.EscapeDataString(repository.Path)}", cancellationToken);

        matches.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await matches.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetArrayLength().Should().Be(1);
            result.RootElement[0].GetProperty("name").GetString().Should().Be("RepoA");
        }

        details.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await details.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetProperty("name").GetString().Should().Be("RepoA");
        }

        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
        oldList.StatusCode.Should().Be(HttpStatusCode.NotFound);
        oldDetails.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Api_ShouldGroupWorktreesAndFilterEachFamilyMember()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        var primary = new RepositoryInfo
        {
            Name = "Repo",
            Path = @"C:\repos\Repo\",
            SafePath = "c:/repos/repo",
            CurrentBranch = "main",
        };
        var worktree = new RepositoryInfo
        {
            Name = "feature",
            Path = @"C:\worktrees\feature",
            SafePath = "c:/worktrees/feature",
            WorktreePrimaryPath = "c:/repos/repo",
            CurrentBranch = "feature",
            LocalModified = 1,
            BehindBy = 1,
        };
        var cleanWorktree = new RepositoryInfo
        {
            Name = "clean",
            Path = @"C:\worktrees\clean",
            SafePath = "c:/worktrees/clean",
            WorktreePrimaryPath = @"C:\REPOS\REPO\",
            CurrentBranch = "other",
        };
        var orphan = new RepositoryInfo
        {
            Name = "orphan",
            Path = @"C:\worktrees\orphan",
            SafePath = "c:/worktrees/orphan",
            WorktreePrimaryPath = @"C:\repos\missing",
            CurrentBranch = "other",
        };
        var store = A.Fake<IRepositoryStore>();
        A.CallTo(() => store.Items).Returns([worktree, primary, orphan, cleanWorktree]);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = McpModule.BuildApplication(builder, store, new McpConfiguration());
        await app.StartAsync(cancellationToken);
        using var client = app.GetTestClient();

        using HttpResponseMessage all = await client.GetAsync("/api/v1/repositories/", cancellationToken);
        all.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await all.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetArrayLength().Should().Be(2);
            JsonElement orphanResult = result.RootElement[1];
            orphanResult.GetProperty("name").GetString().Should().Be("orphan");
            orphanResult.GetProperty("worktrees").GetArrayLength().Should().Be(0);
            JsonElement parent = result.RootElement[0];
            parent.GetProperty("name").GetString().Should().Be("Repo");
            parent.GetProperty("currentBranch").GetString().Should().Be("main");
            parent.GetProperty("hasLocalChanges").GetBoolean().Should().BeFalse();
            JsonElement children = parent.GetProperty("worktrees");
            children.GetArrayLength().Should().Be(2);
            children[0].GetProperty("name").GetString().Should().Be("clean");
            JsonElement child = children[1];
            child.GetProperty("name").GetString().Should().Be("feature");
            child.GetProperty("path").GetString().Should().Be(worktree.Path);
            child.GetProperty("currentBranch").GetString().Should().Be("feature");
            child.GetProperty("hasLocalChanges").GetBoolean().Should().BeTrue();
            child.GetProperty("hasUnpushedChanges").GetBoolean().Should().BeTrue();
            child.GetProperty("isBehind").GetBoolean().Should().BeTrue();
        }

        using HttpResponseMessage filtered = await client.GetAsync(
            "/api/v1/repositories/?branch=feature&hasLocalChanges=true&isBehind=true", cancellationToken);
        filtered.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetArrayLength().Should().Be(1);
            result.RootElement[0].GetProperty("name").GetString().Should().Be("Repo");
            JsonElement children = result.RootElement[0].GetProperty("worktrees");
            children.GetArrayLength().Should().Be(1);
            children[0].GetProperty("name").GetString().Should().Be("feature");
        }

        using HttpResponseMessage parentOnly = await client.GetAsync("/api/v1/repositories/?branch=main", cancellationToken);
        parentOnly.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await parentOnly.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetArrayLength().Should().Be(1);
            result.RootElement[0].GetProperty("worktrees").GetArrayLength().Should().Be(0);
        }

        using HttpResponseMessage noMatch = await client.GetAsync(
            "/api/v1/repositories/?branch=main&hasLocalChanges=true", cancellationToken);
        noMatch.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await noMatch.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetArrayLength().Should().Be(0);
        }

        using HttpResponseMessage detail = await client.GetAsync(
            $"/api/v1/repositories/by-path?path={Uri.EscapeDataString(worktree.Path)}", cancellationToken);
        detail.StatusCode.Should().Be(HttpStatusCode.OK);
        using (JsonDocument result = JsonDocument.Parse(await detail.Content.ReadAsStringAsync(cancellationToken)))
        {
            result.RootElement.GetProperty("name").GetString().Should().Be("feature");
        }
    }
}
