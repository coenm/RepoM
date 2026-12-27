namespace RepoM.Plugin.Mcp.Tests;

using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.Core.Repositories.Store;
using Xunit;

public class McpAuthenticationTests
{
    [Fact]
    public async Task Server_ShouldRequireApiKey_WhenConfigured()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var app = CreateInMemoryServer("test-api-key");
        await app.StartAsync(cancellationToken);
        using var client = ConfigureClient(app.GetTestClient());
        using HttpResponseMessage missing = await SendInitializeAsync(client, null, cancellationToken);
        using HttpResponseMessage wrong = await SendInitializeAsync(client, ["wrong-key"], cancellationToken);
        using HttpResponseMessage multiple = await SendInitializeAsync(client, ["test-api-key", "wrong-key"], cancellationToken);
        using HttpResponseMessage correct = await SendInitializeAsync(client, ["test-api-key"], cancellationToken);
        using HttpResponseMessage apiMissing = await client.GetAsync("/api/v1/repositories/", cancellationToken);
        using var apiRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/repositories/");
        apiRequest.Headers.TryAddWithoutValidation("X-Api-Key", "test-api-key");
        using HttpResponseMessage apiCorrect = await client.SendAsync(apiRequest, cancellationToken);

        missing.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        multiple.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        correct.StatusCode.Should().Be(HttpStatusCode.OK);
        (await correct.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("protocolVersion");
        apiMissing.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        apiCorrect.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Server_ShouldAllowRequestsWithoutApiKey_WhenNotConfigured()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        await using var app = CreateInMemoryServer(null);
        await app.StartAsync(cancellationToken);
        using var client = ConfigureClient(app.GetTestClient());
        using HttpResponseMessage response = await SendInitializeAsync(client, null, cancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync(cancellationToken)).Should().Contain("protocolVersion");
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Server_ShouldEnforceApiKey_OverLocalHttp()
    {
        int port = GetAvailablePort();
        var module = new McpModule(A.Fake<IRepositoryStore>(),
            new McpConfiguration { Port = port, ApiKey = "test-api-key" }, NullLogger.Instance);
        using var client = ConfigureClient(new HttpClient { BaseAddress = new Uri($"http://localhost:{port}") });
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));

        try
        {
            await module.StartAsync();
            using HttpResponseMessage missing = await SendWhenReadyAsync(client, timeout.Token);
            using HttpResponseMessage correct = await SendInitializeAsync(client, ["test-api-key"], timeout.Token);

            missing.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            correct.StatusCode.Should().Be(HttpStatusCode.OK);
            (await correct.Content.ReadAsStringAsync(timeout.Token)).Should().Contain("protocolVersion");
        }
        finally
        {
            await module.StopAsync();
        }
    }

    private static WebApplication CreateInMemoryServer(string? apiKey)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        return McpModule.BuildApplication(builder, A.Fake<IRepositoryStore>(), new McpConfiguration { ApiKey = apiKey });
    }

    private static int GetAvailablePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static HttpClient ConfigureClient(HttpClient client)
    {
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        return client;
    }

    private static async Task<HttpResponseMessage> SendInitializeAsync(HttpClient client, string[]? apiKeys, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"RepoMTests","version":"1.0"}}}
                """, Encoding.UTF8, "application/json"),
        };
        if (apiKeys is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Api-Key", apiKeys);
        }

        return await client.SendAsync(request, cancellationToken);
    }

    private static async Task<HttpResponseMessage> SendWhenReadyAsync(HttpClient client, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await SendInitializeAsync(client, null, cancellationToken);
            }
            catch (HttpRequestException) when (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            }
        }
    }
}
