namespace RepoM.App.Tests.ViewModels;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using RepoM.ActionMenu.Interface.ActionMenuFactory;
using RepoM.ActionMenu.Interface.UserInterface;
using RepoM.Api.Git;
using RepoM.UI.RepositoryActions;
using RepoM.UI.Services;
using RepoM.UI.ViewModels;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Repositories;
using RepoM.Core.Repositories.Favorite;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Persistence;
using RepoM.Core.Repositories.Reading;
using RepoM.Core.Repositories.Scanning;
using RepoM.Core.Repositories.Store;
using RepoM.Core.Repositories.Watching;
using SimpleInjector;
using Xunit;

public class RepositoryListViewModelTests
{
    private readonly ITestOutputHelper _output;

    public RepositoryListViewModelTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task HoverPrefetch_ShouldReturnRootWithoutEvaluatingBlockedDeferredSubmenu()
    {
        var repository = CreateRepositoryViewModel();
        var factory = A.Fake<IUserMenuActionMenuFactory>();
        var context = A.Fake<IActionMenuGenerationContext>();
        var captured = A.Fake<IActionMenuGenerationContext>();
        A.CallTo(() => context.Clone()).Returns(captured);
        var childStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseChild = new TaskCompletionSource<UserInterfaceRepositoryActionBase[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var rootBuilt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        IActionMenuGenerationContext? usedContext = null;
        var deferred = new DeferredSubActionsUserInterfaceRepositoryAction("Slow submenu", repository.Repository, context, ctx =>
        {
            usedContext = ctx;
            childStarted.TrySetResult();
            return releaseChild.Task;
        });
        A.CallTo(() => factory.CreateMenuAsync(A<IRepository>._)).Returns(BuildRoot());
        var logger = A.Fake<ILogger>();
        var sut = CreateSut(menuFactory: factory, logger: logger);
        sut.SelectedRepository = repository;
        var timer = Stopwatch.StartNew();

        try
        {
            sut.StartContextMenuPrefetch(repository);
            await rootBuilt.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var entries = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            _output.WriteLine("Hover-to-root ready: {0:F1} ms, with deferred work still blocked.", timer.Elapsed.TotalMilliseconds);
            childStarted.Task.IsCompleted.Should().BeFalse();
            var item = entries.Should().ContainSingle().Subject.Should().BeOfType<RepositoryMenuItemViewModel>().Subject;
            Task<IReadOnlyList<IRepositoryMenuEntryViewModel>> children = item.LoadChildrenAsync();
            await childStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            children.IsCompleted.Should().BeFalse();
            usedContext.Should().BeSameAs(captured);
            releaseChild.SetResult([]);
            (await children).Should().BeEmpty();
            A.CallTo(() => factory.CreateMenuAsync(A<IRepository>._)).MustHaveHappenedOnceExactly();
            string[] messages = Fake.GetCalls(logger)
                .Where(call => call.Method.Name == nameof(ILogger.Log))
                .Select(call => call.Arguments[2]!.ToString()!).ToArray();
            messages.Should().Contain(message => message.Contains("Git refresh", StringComparison.Ordinal));
            messages.Should().Contain(message => message.Contains("evaluation", StringComparison.Ordinal));
            messages.Should().Contain(message => message.Contains("prefetch hit", StringComparison.Ordinal));
            messages.Should().Contain(message => message.Contains("deferred submenu", StringComparison.Ordinal));
            foreach (string message in messages)
            {
                _output.WriteLine(message);
            }
        }
        finally
        {
            releaseChild.TrySetResult([]);
        }

        async IAsyncEnumerable<UserInterfaceRepositoryActionBase> BuildRoot()
        {
            await Task.Yield();
            yield return deferred;
            rootBuilt.TrySetResult();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoadChildrenAsync_ShouldShareOneTaskAcrossConcurrentCallers(bool fail)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<IReadOnlyList<IRepositoryMenuEntryViewModel>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var item = new RepositoryMenuItemViewModel("Submenu", true, null, () =>
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            return release.Task;
        });
        var tasks = new Task<IReadOnlyList<IRepositoryMenuEntryViewModel>>[32];
        try
        {
            await Task.Run(() => Parallel.For(0, tasks.Length, i => tasks[i] = item.LoadChildrenAsync()));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            calls.Should().Be(1);
            tasks.Should().OnlyContain(task => ReferenceEquals(task, tasks[0]));
            if (fail)
            {
                var error = new InvalidOperationException("Submenu failed");
                release.SetException(error);
                foreach (Task<IReadOnlyList<IRepositoryMenuEntryViewModel>> task in tasks)
                {
                    Func<Task> act = async () => await task;
                    (await act.Should().ThrowExactlyAsync<InvalidOperationException>()).Which.Should().BeSameAs(error);
                }
            }
            else
            {
                release.SetResult([]);
                await Task.WhenAll(tasks);
            }

            item.LoadChildrenAsync().Should().BeSameAs(tasks[0]);
            calls.Should().Be(1);
        }
        finally
        {
            release.TrySetResult([]);
        }
    }

    [Fact]
    public async Task CancelledOpen_ShouldNotWaitForNonCancellablePrefetch()
    {
        var repository = CreateRepositoryViewModel();
        var factory = A.Fake<IUserMenuActionMenuFactory>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        A.CallTo(() => factory.CreateMenuAsync(A<IRepository>._)).Returns(BuildRoot());
        var sut = CreateSut(menuFactory: factory);
        sut.SelectedRepository = repository;
        using var cancellation = new CancellationTokenSource();
        try
        {
            sut.StartContextMenuPrefetch(repository);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            var opening = sut.CreateContextMenuEntriesAsync(cancellation.Token);
            cancellation.Cancel();
            Func<Task> act = async () => await opening.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
            await act.Should().ThrowAsync<OperationCanceledException>();
        }
        finally
        {
            release.TrySetResult();
        }

        async IAsyncEnumerable<UserInterfaceRepositoryActionBase> BuildRoot()
        {
            started.TrySetResult();
            await release.Task;
            yield return new UserInterfaceRepositoryAction("Open", repository.Repository);
        }
    }

    [Fact]
    public void Ctor_ShouldThrow_WhenArgumentNull()
    {
        // arrange
        var monitorService = CreateMonitorService();
        var executor = CreateActionExecutor(_ => { });
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        var command = A.Fake<System.Windows.Input.ICommand>();

        // act
        Action act1 = () => _ = new RepositoryListViewModel(null!, executor, menuFactory, NullLogger.Instance, command);
        Action act2 = () => _ = new RepositoryListViewModel(monitorService, null!, menuFactory, NullLogger.Instance, command);
        Action act3 = () => _ = new RepositoryListViewModel(monitorService, executor, null!, NullLogger.Instance, command);
        Action act4 = () => _ = new RepositoryListViewModel(monitorService, executor, menuFactory, null!, command);
        Action act5 = () => _ = new RepositoryListViewModel(monitorService, executor, menuFactory, NullLogger.Instance, null!);

        // assert
        act1.Should().ThrowExactly<ArgumentNullException>();
        act2.Should().ThrowExactly<ArgumentNullException>();
        act3.Should().ThrowExactly<ArgumentNullException>();
        act4.Should().ThrowExactly<ArgumentNullException>();
        act5.Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public void SettingProperties_ShouldRaisePropertyChanged()
    {
        // arrange
        var sut = CreateSut();
        var propertyNames = new List<string?>();
        sut.PropertyChanged += (_, e) => propertyNames.Add(e.PropertyName);
        var items = new[] { "a", "b" };
        var repository = CreateRepositoryViewModel();

        // act
        sut.ItemsSource = items;
        sut.SelectedRepository = repository;

        // assert
        propertyNames.Should().Contain(nameof(RepositoryListViewModel.ItemsSource));
        propertyNames.Should().Contain(nameof(RepositoryListViewModel.SelectedRepository));
        sut.ItemsSource.Should().BeSameAs(items);
        sut.SelectedRepository.Should().BeSameAs(repository);
    }

    [Fact]
    public async Task CreateContextMenuEntriesAsync_ShouldReturnEmpty_WhenNothingSelected()
    {
        // arrange
        var sut = CreateSut();

        // act
        var result = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken);

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateContextMenuEntriesAsync_ShouldCreateEntries_ForRegularAndDeferredActions()
    {
        // arrange
        var repository = CreateRepositoryViewModel();
        var updatedInfo = CreateRepositoryInfo(currentBranch: "develop");
        var monitorService = CreateMonitorService(updatedInfo);
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        var context = A.Fake<IActionMenuGenerationContext>();
        A.CallTo(() => context.Clone()).Returns(context);

        var regularAction = new UserInterfaceRepositoryAction("Open", repository.Repository)
        {
            RepositoryCommand = new TestRepositoryCommand(),
        };

        var deferredAction = new DeferredSubActionsUserInterfaceRepositoryAction(
            "More",
            repository.Repository,
            context,
            _ => Task.FromResult<UserInterfaceRepositoryActionBase[]>(
            [
                new UserInterfaceRepositoryAction("SubAction", repository.Repository)
                {
                    RepositoryCommand = new TestRepositoryCommand(),
                },
            ]));

        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._)).Returns(GetMenuActions(repository.Repository,
        [
            new UserInterfaceSeparatorRepositoryAction(repository.Repository),
            regularAction,
            deferredAction,
        ]));

        var sut = CreateSut(monitorService: monitorService, menuFactory: menuFactory);
        sut.SelectedRepository = repository;

        // act
        var result = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken);

        // assert
        result.Should().HaveCount(3);
        result[0].Should().BeSameAs(RepositoryMenuSeparatorViewModel.Instance);

        result[1].Should().BeOfType<RepositoryMenuItemViewModel>();
        var regularEntry = (RepositoryMenuItemViewModel)result[1];
        regularEntry.Header.Should().Be("Open");
        regularEntry.IsEnabled.Should().BeTrue();
        regularEntry.HasSubItems.Should().BeFalse();

        result[2].Should().BeOfType<RepositoryMenuItemViewModel>();
        var deferredEntry = (RepositoryMenuItemViewModel)result[2];
        deferredEntry.HasSubItems.Should().BeTrue();
        IReadOnlyList<IRepositoryMenuEntryViewModel> childEntries = await deferredEntry.LoadChildrenAsync();
        childEntries.Should().ContainSingle();
        childEntries[0].Should().BeOfType<RepositoryMenuItemViewModel>();
        ((RepositoryMenuItemViewModel)childEntries[0]).Header.Should().Be("SubAction");

        A.CallTo(() => A.Fake<IRepositoryMonitoringService>().EnableMonitoring(A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task CreateContextMenuEntriesAsync_ShouldEnableMonitoring_ForSelectedRepository()
    {
        // arrange
        var monitoringService = A.Fake<IRepositoryMonitoringService>();
        var repository = CreateRepositoryViewModel(monitoringService: monitoringService);
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._))
            .Returns(GetMenuActions(repository.Repository, [new UserInterfaceRepositoryAction("Open", repository.Repository)]));
        var sut = CreateSut(menuFactory: menuFactory);
        sut.SelectedRepository = repository;

        // act
        _ = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken);

        // assert
        A.CallTo(() => monitoringService.EnableMonitoring(repository.Repository.SafePath)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task InvokeDefaultActionOnSelectionAsync_ShouldNotCreateMenu_WhenRepositoryWasNotFound()
    {
        // arrange
        var repository = CreateRepositoryViewModel(info: CreateRepositoryInfo(wasFound: false));
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        var sut = CreateSut(menuFactory: menuFactory);
        sut.SelectedRepository = repository;

        // act
        await sut.InvokeDefaultActionOnSelectionAsync();

        // assert
        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task InvokeDefaultActionOnSelectionAsync_ShouldDoNothing_WhenNoSelectedRepository()
    {
        // arrange
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        var sut = CreateSut(menuFactory: menuFactory);

        // act
        await sut.InvokeDefaultActionOnSelectionAsync();

        // assert
        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._)).MustNotHaveHappened();
    }

    [Fact]
    public void SettingItemsSource_SamReference_ShouldNotRaisePropertyChanged()
    {
        // arrange
        var items = new[] { "a", "b" };
        var sut = CreateSut();
        sut.ItemsSource = items;
        var propertyChangedCount = 0;
        sut.PropertyChanged += (_, _) => propertyChangedCount++;

        // act
        sut.ItemsSource = items;

        // assert
        propertyChangedCount.Should().Be(0);
    }

    [Fact]
    public void SettingSelectedRepository_SameReference_ShouldNotRaisePropertyChanged()
    {
        // arrange
        var repository = CreateRepositoryViewModel();
        var sut = CreateSut();
        sut.SelectedRepository = repository;
        var propertyChangedCount = 0;
        sut.PropertyChanged += (_, _) => propertyChangedCount++;

        // act
        sut.SelectedRepository = repository;

        // assert
        propertyChangedCount.Should().Be(0);
    }

    [Fact]
    public void SettingSelectedRepository_ToNull_ShouldRaisePropertyChanged()
    {
        // arrange
        var repository = CreateRepositoryViewModel();
        var sut = CreateSut();
        sut.SelectedRepository = repository;
        var propertyNames = new List<string?>();
        sut.PropertyChanged += (_, e) => propertyNames.Add(e.PropertyName);

        // act
        sut.SelectedRepository = null;

        // assert
        propertyNames.Should().Contain(nameof(RepositoryListViewModel.SelectedRepository));
        sut.SelectedRepository.Should().BeNull();
    }

    [Fact]
    public async Task CreateContextMenuEntriesAsync_ShouldSkipUnknownActionTypes()
    {
        // arrange
        var repository = CreateRepositoryViewModel();
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._))
            .Returns(GetMenuActions(repository.Repository,
            [
                new UserInterfaceRepositoryAction("Open", repository.Repository) { RepositoryCommand = new TestRepositoryCommand() },
                new UserInterfaceSeparatorRepositoryAction(repository.Repository),
            ]));
        var sut = CreateSut(menuFactory: menuFactory);
        sut.SelectedRepository = repository;

        // act
        var result = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken);

        // assert
        result.Should().HaveCount(2);
        result[0].Should().BeOfType<RepositoryMenuItemViewModel>();
        result[1].Should().BeSameAs(RepositoryMenuSeparatorViewModel.Instance);
    }

    [Fact]
    public async Task CreateContextMenuEntriesAsync_ShouldMapDisabledAction()
    {
        // arrange
        var repository = CreateRepositoryViewModel();
        var menuFactory = A.Fake<IUserMenuActionMenuFactory>();
        var disabledAction = new UserInterfaceRepositoryAction("Disabled", repository.Repository)
        {
            CanExecute = false,
            RepositoryCommand = new TestRepositoryCommand(),
        };
        A.CallTo(() => menuFactory.CreateMenuAsync(A<IRepository>._))
            .Returns(GetMenuActions(repository.Repository, [disabledAction]));
        var sut = CreateSut(menuFactory: menuFactory);
        sut.SelectedRepository = repository;

        // act
        var result = await sut.CreateContextMenuEntriesAsync(TestContext.Current.CancellationToken);

        // assert
        result.Should().ContainSingle();
        var entry = (RepositoryMenuItemViewModel)result[0];
        entry.IsEnabled.Should().BeFalse();
        entry.Header.Should().Be("Disabled");
    }

    [Fact]
    public void AddQuickFilterTagCommand_ShouldBeExposed()
    {
        // arrange
        var command = A.Fake<System.Windows.Input.ICommand>();
        var sut = new RepositoryListViewModel(
            CreateMonitorService(),
            CreateActionExecutor(_ => { }),
            A.Fake<IUserMenuActionMenuFactory>(),
            NullLogger.Instance,
            command);

        // act & assert
        sut.AddQuickFilterTagCommand.Should().BeSameAs(command);
    }

    private static RepositoryListViewModel CreateSut(
        IRepositoryMonitorService? monitorService = null,
        IUserMenuActionMenuFactory? menuFactory = null,
        ActionExecutor? executor = null,
        ILogger? logger = null)
    {
        return new RepositoryListViewModel(
            monitorService ?? CreateMonitorService(),
            executor ?? CreateActionExecutor(_ => { }),
            menuFactory ?? A.Fake<IUserMenuActionMenuFactory>(),
            logger ?? NullLogger.Instance,
            A.Dummy<System.Windows.Input.ICommand>());
    }

    internal static RepositoryMonitorService CreateMonitorService(RepositoryInfo? updatedInfo = null)
    {
        var scanner = A.Fake<IRepositoryScanner>();
        var watcher = A.Fake<IRepositoryWatcher>();
        var reader = A.Fake<IRepositoryInfoReader>();
        var store = new RepositoryStore();
        var fileSystem = new MockFileSystem();
        var monitoringState = A.Fake<IRepositoryMonitoringService>();
        var monitoringEvents = A.Fake<IRepositoryMonitoringEvents>();
        var snapshotStore = A.Fake<IRepositorySnapshotStore>();
        A.CallTo(() => snapshotStore.LoadAsync(default)).Returns([]);
        A.CallTo(() => snapshotStore.SaveAsync(A<IEnumerable<RepositoryInfo>>._, default)).Returns(Task.CompletedTask);

        if (updatedInfo != null)
        {
            A.CallTo(() => reader.ReadAsync(updatedInfo.Path, default)).Returns(updatedInfo);
        }

        return new RepositoryMonitorService(
            scanner,
            watcher,
            reader,
            store,
            fileSystem,
            () => [],
            monitoringState,
            monitoringEvents,
            snapshotStore,
            new RepositoryMonitorServiceConfiguration(TimeSpan.FromMilliseconds(10)),
            NullLogger.Instance);
    }

    private static ActionExecutor CreateActionExecutor(Action<TestRepositoryCommand> onExecute)
    {
        var container = new Container();
        container.RegisterInstance<ICommandExecutor<TestRepositoryCommand>>(new TestRepositoryCommandExecutor(onExecute));
        return new ActionExecutor(container, NullLogger.Instance);
    }

    private static RepositoryViewModel CreateRepositoryViewModel(
        RepositoryInfo? info = null,
        IFavoriteService? favoriteService = null,
        IRepositoryMonitoringService? monitoringService = null,
        IRepositoryMonitoringEvents? monitoringEvents = null)
    {
        return new RepositoryViewModel(
            info ?? CreateRepositoryInfo(),
            favoriteService ?? A.Fake<IFavoriteService>(),
            monitoringService ?? A.Fake<IRepositoryMonitoringService>(),
            monitoringEvents ?? A.Fake<IRepositoryMonitoringEvents>());
    }

    private static RepositoryInfo CreateRepositoryInfo(string currentBranch = "main", bool wasFound = true)
    {
        return new RepositoryInfo
        {
            Path = @"C:\Repos\RepoM",
            SafePath = "C:/Repos/RepoM",
            Name = "RepoM",
            CurrentBranch = currentBranch,
            Branches = [currentBranch],
            LocalBranches = [currentBranch],
            Tags = ["work"],
            LastUpdated = DateTimeOffset.UtcNow.AddMinutes(-10),
            LastSeen = DateTimeOffset.UtcNow.AddMinutes(-10),
            WasFound = wasFound,
        };
    }

    private static async IAsyncEnumerable<UserInterfaceRepositoryActionBase> GetMenuActions(IRepository repository, IEnumerable<UserInterfaceRepositoryActionBase> actions)
    {
        _ = repository;
        foreach (UserInterfaceRepositoryActionBase action in actions)
        {
            yield return action;
            await Task.Yield();
        }
    }

    private sealed class TestRepositoryCommand : IRepositoryCommand
    {
        public string Name { get; } = nameof(TestRepositoryCommand);
    }

    private sealed class TestRepositoryCommandExecutor : ICommandExecutor<TestRepositoryCommand>
    {
        private readonly Action<TestRepositoryCommand> _onExecute;

        public TestRepositoryCommandExecutor(Action<TestRepositoryCommand> onExecute)
        {
            _onExecute = onExecute;
        }

        public void Execute(IRepository repository, TestRepositoryCommand action)
        {
            _ = repository;
            _onExecute(action);
        }
    }
}