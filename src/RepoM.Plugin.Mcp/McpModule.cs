namespace RepoM.Plugin.Mcp;

using System;
using System.Threading;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HostFiltering;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin;
using RepoM.Core.Repositories.Store;

[UsedImplicitly]
internal class McpModule : IModule
{
    private readonly IRepositoryStore _repositoryStore;
    private readonly IMcpConfiguration _configuration;
    private readonly ILogger _logger;
    private WebApplication? _app;

    public McpModule(
        IRepositoryStore repositoryStore,
        IMcpConfiguration configuration,
        ILogger logger)
    {
        _repositoryStore = repositoryStore ?? throw new ArgumentNullException(nameof(repositoryStore));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public Task StartAsync()
    {
        if (_configuration is { EnableMcp: false, EnableHttpApi: false, })
        {
            _logger.LogInformation("MCP server and HTTP API are disabled.");
            return Task.CompletedTask;
        }

        try
        {
            var builder = WebApplication.CreateSlimBuilder();

            builder.WebHost.ConfigureKestrel(options =>
            {
                options.ListenLocalhost(_configuration.Port);
            });

            _app = BuildApplication(builder, _repositoryStore, _configuration);

            _ = Task.Run(async () =>
            {
                try
                {
                    await _app.RunAsync().ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    // Expected during shutdown
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "MCP server encountered an error. {Message}", ex.Message);
                }
            });

            _logger.LogInformation(
                "RepoM endpoints started on port {Port}. MCP: {McpEnabled}; HTTP API: {HttpApiEnabled}.",
                _configuration.Port,
                _configuration.EnableMcp,
                _configuration.EnableHttpApi);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start MCP server. {Message}", ex.Message);
        }

        return Task.CompletedTask;
    }

    internal static WebApplication BuildApplication(
        WebApplicationBuilder builder,
        IRepositoryStore repositoryStore,
        IMcpConfiguration configuration)
    {
        builder.Logging.ClearProviders();

        // Restrict accepted Host header values to loopback names only (DNS rebinding protection).
        builder.Services.Configure<HostFilteringOptions>(options =>
        {
            options.AllowedHosts = ["localhost", "127.0.0.1", "[::1]",];
        });

        if (configuration.EnableMcp || configuration.EnableHttpApi)
        {
            builder.Services.AddSingleton(repositoryStore);
        }

        if (configuration.EnableMcp)
        {
            builder.Services
                .AddMcpServer(options =>
                {
                    options.ServerInfo = new()
                    {
                        Name = "RepoM",
                        Version = typeof(McpModule).Assembly.GetName().Version?.ToString() ?? "0.0.0",
                    };
                })
                .WithHttpTransport()
                .WithToolsFromAssembly(typeof(McpModule).Assembly);
        }

        var app = builder.Build();
        app.UseHostFiltering();

        if (configuration.ApiKey is { } apiKey)
        {
            app.UseMiddleware<ApiKeyMiddleware>(apiKey);
        }

        if (configuration.EnableMcp)
        {
            app.MapMcp("/mcp");
        }

        if (configuration.EnableHttpApi)
        {
            RepositoryApi.MapEndpoints(app);
        }

        return app;
    }

    public async Task StopAsync()
    {
        if (_app != null)
        {
            _logger.LogInformation("MCP server stopping.");

            try
            {
                await _app.StopAsync(CancellationToken.None).ConfigureAwait(false);
                await _app.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error stopping MCP server. {Message}", ex.Message);
            }

            _app = null;
        }
    }
}
