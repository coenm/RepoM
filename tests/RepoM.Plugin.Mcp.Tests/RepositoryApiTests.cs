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
            "/api/repositories?nameFilter=repo&branch=mai", cancellationToken);
        using HttpResponseMessage details = await client.GetAsync(
            $"/api/repositories/by-path?path={Uri.EscapeDataString(repository.Path)}", cancellationToken);
        using HttpResponseMessage missing = await client.GetAsync(
            "/api/repositories/by-path?path=C%3A%2Fmissing", cancellationToken);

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
    }
}
