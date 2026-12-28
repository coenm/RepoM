namespace RepoM.Plugin.Mcp.Tests;

using System;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RepoM.Core.Repositories.Store;
using Xunit;

public class McpModuleTests
{
    [Fact]
    public void Constructor_ShouldRejectMissingDependencies()
    {
        var store = A.Fake<IRepositoryStore>();
        var configuration = A.Fake<IMcpConfiguration>();
        var logger = A.Fake<ILogger>();
        Action missingStore = () => _ = new McpModule(null!, configuration, logger);
        Action missingConfiguration = () => _ = new McpModule(store, null!, logger);
        Action missingLogger = () => _ = new McpModule(store, configuration, null!);

        missingStore.Should().Throw<ArgumentNullException>().WithParameterName("repositoryStore");
        missingConfiguration.Should().Throw<ArgumentNullException>().WithParameterName("configuration");
        missingLogger.Should().Throw<ArgumentNullException>().WithParameterName("logger");
    }

    [Fact]
    public async Task StartAsync_ShouldLogConfigurationFailure()
    {
        var configuration = A.Fake<IMcpConfiguration>();
        var logger = A.Fake<ILogger>();
        var failure = new InvalidOperationException("Configuration unavailable");
        A.CallTo(() => configuration.EnableMcp).Returns(false);
        A.CallTo(() => configuration.EnableHttpApi).Returns(true);
        A.CallTo(() => configuration.Port).Throws(failure);
        var module = new McpModule(A.Fake<IRepositoryStore>(), configuration, logger);

        await module.StartAsync();

        Fake.GetCalls(logger).Should().Contain(call =>
            call.Method.Name == nameof(ILogger.Log) &&
            Equals(call.Arguments[0], LogLevel.Error) &&
            ReferenceEquals(call.Arguments[3], failure));
    }

    [Fact]
    public async Task StartAsync_ShouldNotStartServer_WhenAllEndpointsAreDisabled()
    {
        var logger = A.Fake<ILogger>();
        var configuration = new McpConfiguration { EnableMcp = false, EnableHttpApi = false };
        var module = new McpModule(A.Fake<IRepositoryStore>(), configuration, logger);

        await module.StartAsync();
        await module.StopAsync();

        Fake.GetCalls(logger).Should().Contain(call =>
            call.Method.Name == nameof(ILogger.Log) &&
            Equals(call.Arguments[0], LogLevel.Information) &&
            call.Arguments[2]!.ToString()!.Contains("disabled", StringComparison.Ordinal));
    }

    [Fact]
    public async Task StopAsync_ShouldLogHostShutdownFailure()
    {
        var logger = A.Fake<ILogger>();
        var store = A.Fake<IRepositoryStore>();
        var configuration = new McpConfiguration();
        var failure = new InvalidOperationException("Shutdown failed");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IHostedService>(new FailingShutdownService(failure));
        await using var app = McpModule.BuildApplication(builder, store, configuration);
        await app.StartAsync(TestContext.Current.CancellationToken);
        var module = new McpModule(store, configuration, logger);
        // Inject an in-memory host to exercise shutdown failures without opening a socket.
        FieldInfo? appField = typeof(McpModule).GetField("_app", BindingFlags.Instance | BindingFlags.NonPublic);
        appField.Should().NotBeNull();
        appField.SetValue(module, app);

        await module.StopAsync();

        Fake.GetCalls(logger).Should().Contain(call =>
            call.Method.Name == nameof(ILogger.Log) &&
            Equals(call.Arguments[0], LogLevel.Error) &&
            call.Arguments[3] != null &&
            call.Arguments[3]!.ToString()!.Contains("Shutdown failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BuildApplication_ShouldExposeOnlyEnabledEndpoints()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = McpModule.BuildApplication(
            builder,
            A.Fake<IRepositoryStore>(),
            new McpConfiguration { EnableMcp = false });
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        using var httpApiResponse = await client.GetAsync(
            "/api/v1/repositories/",
            TestContext.Current.CancellationToken);
        using var disabledMcpResponse = await client.PostAsync(
            "/mcp",
            new StringContent("{}"),
            TestContext.Current.CancellationToken);

        httpApiResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.OK);
        disabledMcpResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BuildApplication_ShouldReturnNotFoundForDisabledHttpApi()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = McpModule.BuildApplication(
            builder,
            A.Fake<IRepositoryStore>(),
            new McpConfiguration { EnableHttpApi = false });
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(
            "/api/v1/repositories/",
            TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task BuildApplication_ShouldExposeNoEndpoints_WhenAllEndpointsAreDisabled()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        await using var app = McpModule.BuildApplication(
            builder,
            A.Fake<IRepositoryStore>(),
            new McpConfiguration { EnableMcp = false, EnableHttpApi = false });
        await app.StartAsync(TestContext.Current.CancellationToken);
        using var client = app.GetTestClient();

        using var apiResponse = await client.GetAsync(
            "/api/v1/repositories/",
            TestContext.Current.CancellationToken);
        using var mcpResponse = await client.PostAsync(
            "/mcp",
            new StringContent("{}"),
            TestContext.Current.CancellationToken);

        apiResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        mcpResponse.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
    }

    private sealed class FailingShutdownService(Exception failure) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.FromException(failure);
    }
}
