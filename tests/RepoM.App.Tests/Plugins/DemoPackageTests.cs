namespace RepoM.App.Tests.Plugins;

using System;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RepoM.ActionMenu.Core;
using RepoM.ActionMenu.Interface.UserInterface;
using RepoM.Api.IO;
using RepoM.Api;
using RepoM.Api.Common;
using RepoM.Api.Plugins;
using RepoM.UI.RepositoryActions;
using RepoM.UI.Services;
using RepoM.Core.Plugin;
using RepoM.Core.Plugin.Common;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryActions.Commands;
using RepoM.Core.Repositories;
using RepoM.Core.Repositories.Adapters;
using RepoM.Core.Repositories.Favorite;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Store;
using RepoM.StartupPlugin.Demo;
using RepoM.UI;
using SimpleInjector;
using Xunit;

public class DemoPackageTests
{
    [Fact]
    public async Task DemoProfile_ShouldInstallAndResetAllSampleFiles()
    {
        var files = new MockFileSystem();
        var paths = new AppDataPathProvider(new AppDataPathConfig { AppSettingsPath = @"C:\DemoSettings", }, files);
        var filenames = new[] { "RepositoryActionsV2.yaml", "RepoM.Filtering.yaml", "RepoM.Ordering.yaml", };

        await DemoProfile.PrepareAsync(files, paths);
        var contents = filenames.ToDictionary(
            filename => filename,
            filename => files.File.ReadAllText(files.Path.Combine(paths.AppDataPath, filename)));
        foreach (var filename in filenames)
        {
            contents[filename].Should().NotBeNullOrWhiteSpace();
            await files.File.WriteAllTextAsync(files.Path.Combine(paths.AppDataPath, filename), "modified", TestContext.Current.CancellationToken);
        }

        await DemoProfile.PrepareAsync(files, paths);

        foreach (var filename in filenames)
        {
            (await files.File.ReadAllTextAsync(files.Path.Combine(paths.AppDataPath, filename), TestContext.Current.CancellationToken)).Should().Be(contents[filename]);
        }
    }

    [Fact]
    public async Task DemoProfile_ShouldEnableWorktrees_AndKeepOtherSettings()
    {
        var files = new MockFileSystem();
        var paths = new AppDataPathProvider(new AppDataPathConfig { AppSettingsPath = @"C:\DemoSettings", }, files);
        files.AddFile(files.Path.Combine(paths.AppDataPath, "appsettings.json"), new MockFileData("""{ "Theme": 1 }"""));

        await DemoProfile.PrepareAsync(files, paths);

        var settings = new FileAppSettingsService(paths, files, NullLogger.Instance);
        settings.EnableWorktrees.Should().BeTrue();
        settings.Theme.Should().Be(AppTheme.Light);
        settings.EnableWorktrees = false;
        await DemoProfile.PrepareAsync(files, paths);
        new FileAppSettingsService(paths, files, NullLogger.Instance).EnableWorktrees.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupPackage_ShouldBeLoadedWhenRequired_EvenIfDisabledInProfile(bool required)
    {
        var files = new MockFileSystem();
        var paths = new AppDataPathProvider(new AppDataPathConfig { AppSettingsPath = @"C:\DemoSettings" }, files);
        await DemoProfile.PrepareAsync(files, paths);
        var plugin = new PluginInfo(typeof(DemoPackage).Assembly.Location, null, [], isRequired: required);
        var settings = new FileAppSettingsService(paths, files, NullLogger.Instance)
        {
            Plugins = [new PluginSettings(plugin.Name, plugin.AssemblyPath, false)],
        };
        var finder = A.Fake<IPluginFinder>();
        A.CallTo(() => finder.FindPlugins(A<string>._)).Returns([plugin]);
        using var store = new RepositoryStore();
        using var container = CreateContainer(store);
        var bootstrapper = new CoreBootstrapper(finder, files, paths, NullLoggerFactory.Instance);

        await bootstrapper.LoadAndRegisterPluginsAsync(container, @"C:\App");

        container.GetInstance<IApplicationPresentation>().UseTray.Should().Be(!required);
        settings.Plugins.Should().ContainSingle().Which.Enabled.Should().BeFalse();
    }

    [Fact]
    public async Task Package_ShouldKeepLifecycleAndRefreshInsideDemo_AndRepopulateAfterClear()
    {
        using var store = new RepositoryStore();
        using var container = CreateContainer(store);
        await new DemoPackage().RegisterServicesAsync(container, A.Fake<IPackageConfiguration>());
        var realMonitor = container.GetInstance<ProductionServices>().Monitor;

        var monitor = container.GetInstance<IRepositoryMonitorService>();
        var module = container.GetAllInstances<IModule>().Single();
        module.Should().BeSameAs(monitor);
        await module.StartAsync();
        var initial = store.Items.OrderBy(repository => repository.Name).ToArray();
        initial.Should().HaveCount(7);
        initial.Should().Contain(repository => !repository.WasFound);
        initial.Should().Contain(repository => repository.HasLocalChanges && repository.IsBehind);
        var primary = initial.Single(repository => repository.Name == "RepoM");
        primary.WorktreePaths.Should().Equal(
            @"C:\RepoM-Demo\RepoM-worktrees\feature-api",
            @"C:\RepoM-Demo\RepoM-worktrees\fix-cache");
        initial.Where(repository => repository.WorktreePrimaryPath == primary.Path)
            .Select(repository => repository.Name)
            .Should().BeEquivalentTo("RepoM - feature/api", "RepoM - fix/cache");

        monitor.RemoveStaleRepositories();
        await monitor.RefreshAllAsync(TestContext.Current.CancellationToken);
        (await monitor.RefreshRepositoryAsync(primary.Path, TestContext.Current.CancellationToken)).Should().BeSameAs(primary);
        store.Count.Should().Be(7);
        monitor.DeactivateMonitoring(primary.SafePath);
        container.GetInstance<IRepositoryMonitoringService>().IsMonitored(primary.SafePath).Should().BeFalse();
        monitor.ActivateMonitoring(primary.SafePath);
        container.GetInstance<IRepositoryMonitoringService>().IsMonitored(primary.SafePath).Should().BeTrue();

        store.Clear();
        monitor.CancelAllScans();
        await monitor.ScanAsync(TestContext.Current.CancellationToken);
        store.Items.OrderBy(repository => repository.Name).Should().BeEquivalentTo(initial);
        await module.StopAsync();
        monitor.Dispose();

        Fake.GetCalls(realMonitor).Should().BeEmpty("the real monitor must never start, refresh, persist or dispose");
    }

    [Fact]
    public async Task Package_ShouldSimulateActionsAndKeepFavoritesInMemory()
    {
        using var store = new RepositoryStore();
        using var container = CreateContainer(store);
        await new DemoPackage().RegisterServicesAsync(container, A.Fake<IPackageConfiguration>());
        var production = container.GetInstance<ProductionServices>();
        var favorites = container.GetInstance<IFavoriteStore>();
        favorites.Load().Should().ContainSingle().Which.Should().Be("C:/RepoM-Demo/RepoM");
        favorites.Save(["C:/RepoM-Demo/WebShop"]);
        favorites.Load().Should().Equal("C:/RepoM-Demo/WebShop");

        var presentation = container.GetInstance<IApplicationPresentation>();
        presentation.UseTray.Should().BeFalse();
        presentation.WindowTitle.Should().Be("RepoM - Demo");

        var executor = new ActionExecutor(container, NullLogger.Instance);
        executor.Execute(A.Fake<IRepository>(), GitRepositoryCommand.Fetch).Should().BeTrue();
        Fake.GetCalls(production.GitExecutor).Should().BeEmpty();
        Fake.GetCalls(production.Favorites).Should().BeEmpty();
    }

    [Fact]
    public async Task TerminalMenuAction_ShouldVisualizeSimulatedOutputWithoutLaunchingAProcess()
    {
        var directory = Directory.CreateTempSubdirectory("repom-demo-");
        try
        {
            var files = new FileSystem();
            var paths = new AppDataPathProvider(new AppDataPathConfig { AppSettingsPath = directory.FullName, }, files);
            await DemoProfile.PrepareAsync(files, paths);
            using var store = new RepositoryStore();
            using var container = CreateContainer(store);
            var visualizer = A.Fake<IProcessActionVisualizer>();
            A.CallTo(() => visualizer.Name).Returns("console");
            container.Collection.AppendInstance(visualizer);
            container.RegisterInstance<IFileSystem>(files);
            RepoM.ActionMenu.Core.Bootstrapper.RegisterServices(container);
            await new DemoPackage().RegisterServicesAsync(container, A.Fake<IPackageConfiguration>());
            var repository = A.Fake<IRepository>();
            A.CallTo(() => repository.Path).Returns(@"C:\RepoM-Demo\RepoM");
            var factory = new UserMenuActionMenuFactory(files, paths, container.GetInstance<IUserInterfaceActionMenuFactory>());
            var menu = await factory.CreateMenuAsync(repository).ToListAsync(TestContext.Current.CancellationToken);
            var action = menu.OfType<UserInterfaceRepositoryAction>().Single(item => item.Name == "Open in Terminal");
            var production = container.GetInstance<ProductionServices>();

            var executor = new ActionExecutor(container, NullLogger.Instance);
            executor.Execute(repository, action.RepositoryCommand).Should().BeTrue();

            A.CallTo(() => visualizer.Show(
                A<ProcessActionResult>.That.Matches(result => result.Succeeded
                    && result.ActionName == "Open in Terminal"
                    && result.StandardOutput.Contains("No external process was started.")),
                A<ProcessVisualizationOptions>.That.Matches(options => options.ShowOnSuccess))).MustHaveHappenedOnceExactly();
            Fake.GetCalls(production.VisualizedProcessExecutor).Should().BeEmpty();
            Fake.GetCalls(production.ProcessExecutor).Should().BeEmpty();
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void SimulatedCommand_LogsWithoutLaunchingOrShowingHiddenSuccessfulOutput()
    {
        var logger = A.Fake<ILogger>();
        A.CallTo(() => logger.IsEnabled(LogLevel.Information)).Returns(true);
        var visualizer = A.Fake<IProcessActionVisualizer>();
        A.CallTo(() => visualizer.Name).Returns("console");
        var executor = new DemoCommandExecutorDecorator<VisualizedProcessRepositoryCommand>(
            () => throw new InvalidOperationException("Demo must not resolve the real executor"), logger, [visualizer]);
        var command = new VisualizedProcessRepositoryCommand("Hidden output", "unused.exe", "", "console", new ProcessVisualizationOptions());

        executor.Execute(A.Dummy<IRepository>(), command);

        Fake.GetCalls(logger).Should().Contain(call => call.Method.Name == nameof(ILogger.Log)
            && call.Arguments.Get<LogLevel>(0) == LogLevel.Information
            && call.Arguments[2]!.ToString()!.Contains("no external action was performed", StringComparison.Ordinal));
        Fake.GetCalls(visualizer).Should().NotContain(call => call.Method.Name == nameof(IProcessActionVisualizer.Show));
    }

    [Fact]
    public void Discovery_ShouldSelectOnlyDemoWithoutDiscoveringExternalPlugins()
    {
        var finder = A.Fake<IPluginFinder>();
        A.CallTo(() => finder.FindPlugins(@"C:\App")).Returns(
        [
            new PluginInfo(@"C:\App\RepoM.Plugin.Demo.dll", null, []),
            new PluginInfo(@"C:\App\RepoM.Plugin.Statistics.dll", null, []),
        ]);
        var files = new MockFileSystem();
        files.AddFile(typeof(DemoPackage).Assembly.Location, new MockFileData("plugin"));
        var sut = new DemoPluginFinderDecorator(finder, files, new HmacSha256Service());

        var result = sut.FindPlugins(@"C:\App").ToArray();

        result.Should().ContainSingle().Which.AssemblyPath.Should().Be(typeof(DemoPackage).Assembly.Location);
        A.CallTo(() => finder.FindPlugins(A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task CancelledScan_ShouldNotPopulateStore()
    {
        using var store = new RepositoryStore();
        var monitor = new DemoRepositoryMonitorDecorator(() => throw new InvalidOperationException(),
            store, new RepositoryMonitoringStateService());

        Func<Task> scan = () => monitor.ScanAsync(new CancellationToken(true));

        await scan.Should().ThrowAsync<OperationCanceledException>();
        store.Count.Should().Be(0);
    }

    private static Container CreateContainer(RepositoryStore store)
    {
        var container = new Container();
        var production = new ProductionServices();
        container.RegisterInstance(production);
        container.RegisterInstance(production.Monitor);
        container.RegisterInstance(production.Favorites);
        container.RegisterInstance(production.GitExecutor);
        container.RegisterInstance(production.ProcessExecutor);
        container.RegisterInstance(production.VisualizedProcessExecutor);
        container.RegisterInstance<IRepositoryStore>(store);
        container.RegisterInstance<IRepositoryMonitoringService>(new RepositoryMonitoringStateService());
        container.RegisterInstance<IApplicationPresentation>(new ApplicationPresentation());
        container.RegisterInstance<ILogger>(NullLogger.Instance);
        container.Collection.Register<IProcessActionVisualizer>(Array.Empty<Type>());
        container.Collection.Append<IModule>(() => container.GetInstance<IRepositoryMonitorService>(), Lifestyle.Singleton);
        return container;
    }

    private sealed class ProductionServices
    {
        public IRepositoryMonitorService Monitor { get; } = A.Fake<IRepositoryMonitorService>();
        public IFavoriteStore Favorites { get; } = A.Fake<IFavoriteStore>();
        public ICommandExecutor<GitRepositoryCommand> GitExecutor { get; } = A.Fake<ICommandExecutor<GitRepositoryCommand>>();
        public ICommandExecutor<StartProcessRepositoryCommand> ProcessExecutor { get; } = A.Fake<ICommandExecutor<StartProcessRepositoryCommand>>();
        public ICommandExecutor<VisualizedProcessRepositoryCommand> VisualizedProcessExecutor { get; } = A.Fake<ICommandExecutor<VisualizedProcessRepositoryCommand>>();
    }
}
