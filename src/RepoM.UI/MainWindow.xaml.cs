namespace RepoM.UI;

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Abstractions;
using System.Linq;
using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Forms;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using DynamicData;
using Microsoft.Extensions.Logging;
using RepoM.Api.Common;
using RepoM.Api.Git;
using RepoM.UI.Plugins;
using RepoM.UI.RepositoryActions;
using RepoM.UI.RepositoryFiltering;
using RepoM.UI.RepositoryOrdering;
using RepoM.UI.Services;
using RepoM.UI.Themes;
using RepoM.UI.ViewModels;
using RepoM.Api.QuickFilter;
using RepoM.Core.Plugin.Common;
using RepoM.Core.Plugin.RepositoryFiltering;
using RepoM.Core.Repositories;
using RepoM.Core.Repositories.Adapters;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Favorite;
using RepoM.Core.Repositories.Store;
using SourceChord.FluentWPF;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : IApplicationWindow
{
    public event EventHandler? Shown;

    Window IApplicationWindow.Window => this;

    private readonly IRepositoryMatcher _repositoryMatcher;
    private readonly IApplicationUpdate _applicationUpdate;
    private bool _closeOnDeactivate = true;
    private static readonly bool _useOffScreenHide =
        string.Equals(Environment.GetEnvironmentVariable("REPOM_HIDE_OFFSCREEN"), "1", StringComparison.Ordinal);

    private enum AcrylicBehavior
    {
        /// <summary>
        /// Current/legacy behavior: acrylic enabled, but temporarily disabled during resize.
        /// </summary>
        Legacy = 0,

        /// <summary>
        /// No acrylic effects at all.
        /// </summary>
        Disabled = 1,

        /// <summary>
        /// Acrylic always enabled and never disabled during resize.
        /// </summary>
        AlwaysOn = 2,
    }

    private static readonly AcrylicBehavior _acrylicBehavior = GetAcrylicBehavior();

    private readonly IRepositoryIgnoreStore _repositoryIgnoreStore;
    private readonly IRepositoryMonitorService _monitorService;
    private readonly IRepositoryStore _store;
    private readonly IFavoriteService _favoriteService;
    private readonly IRepositoryMonitoringService _monitoringService;
    private readonly IRepositoryMonitoringEvents _monitoringEvents;
    private readonly ITranslationService _translationService;
    private readonly IFileSystem _fileSystem;
    private readonly IRepositoryFilteringManager _repositoryFilteringManager;
    private readonly ILogger _logger;
    private readonly IAppDataPathProvider _appDataPathProvider;
    private readonly IRepositoryComparerManager _repositoryComparerManager;
    private readonly IThreadDispatcher _threadDispatcher;
    private readonly IAppSettingsService _appSettingsService;
    private readonly IModuleManager _moduleManager;
    private readonly QuickFilterBarViewModel _quickFilterBarViewModel;
    private readonly RepositoryListViewModel _repositoryListViewModel;
    private readonly IUserMenuActionMenuFactory _userMenuActionFactory;
    private readonly CompositeDisposable _disposables = new();
    private bool _isScanning;
    private bool _isShuttingDown;
    private bool _windowShown;
    private readonly WindowThemeController _themeController;
    private readonly IApplicationPresentation _presentation;

    public MainWindow(
        IRepositoryMonitorService monitorService,
        IRepositoryStore store,
        IFavoriteService favoriteService,
        IRepositoryMonitoringService monitoringService,
        IRepositoryMonitoringEvents monitoringEvents,
        IRepositoryIgnoreStore repositoryIgnoreStore,
        IAppSettingsService appSettingsService,
        ITranslationService translationService,
        IAppDataPathProvider appDataPathProvider,
        IFileSystem fileSystem,
        ActionExecutor executor,
        IRepositoryComparerManager repositoryComparerManager,
        IThreadDispatcher threadDispatcher,
        IRepositoryFilteringManager repositoryFilteringManager,
        IQuickFilterService quickFilterService,
        IEnumerable<INamedQueryParser> namedQueryParsers,
        IModuleManager moduleManager,
        ILogger logger,
        IUserMenuActionMenuFactory userMenuActionFactory,
        IApplicationPresentation presentation,
        IRepositoryMatcher repositoryMatcher,
        IApplicationUpdate applicationUpdate)
    {
        _repositoryMatcher = repositoryMatcher ?? throw new ArgumentNullException(nameof(repositoryMatcher));
        _applicationUpdate = applicationUpdate ?? throw new ArgumentNullException(nameof(applicationUpdate));
        _monitorService = monitorService ?? throw new ArgumentNullException(nameof(monitorService));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _favoriteService = favoriteService ?? throw new ArgumentNullException(nameof(favoriteService));
        _monitoringService = monitoringService ?? throw new ArgumentNullException(nameof(monitoringService));
        _monitoringEvents = monitoringEvents ?? throw new ArgumentNullException(nameof(monitoringEvents));
        _repositoryFilteringManager = repositoryFilteringManager ?? throw new ArgumentNullException(nameof(repositoryFilteringManager));
        ArgumentNullException.ThrowIfNull(quickFilterService);
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(userMenuActionFactory);
        _userMenuActionFactory = userMenuActionFactory;
        _presentation = presentation ?? throw new ArgumentNullException(nameof(presentation));
        _closeOnDeactivate = _presentation.UseTray;
        _translationService = translationService ?? throw new ArgumentNullException(nameof(translationService));
        _repositoryIgnoreStore = repositoryIgnoreStore ?? throw new ArgumentNullException(nameof(repositoryIgnoreStore));
        _appDataPathProvider = appDataPathProvider ?? throw new ArgumentNullException(nameof(appDataPathProvider));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        ArgumentNullException.ThrowIfNull(executor);
        _repositoryComparerManager = repositoryComparerManager ?? throw new ArgumentNullException(nameof(repositoryComparerManager));
        _threadDispatcher = threadDispatcher ?? throw new ArgumentNullException(nameof(threadDispatcher));
        _appSettingsService = appSettingsService ?? throw new ArgumentNullException(nameof(appSettingsService));
        _moduleManager = moduleManager ?? throw new ArgumentNullException(nameof(moduleManager));
        _quickFilterBarViewModel = new QuickFilterBarViewModel(quickFilterService, repositoryFilteringManager, namedQueryParsers, logger);
        _repositoryListViewModel = new RepositoryListViewModel(_monitorService, executor, userMenuActionFactory, _logger, _quickFilterBarViewModel.AddTagCommand)
            {
                MenuPrefetchHoverDelay = TimeSpan.FromMilliseconds(_appSettingsService.MenuPrefetchHoverDelayMilliseconds),
            };

        InitializeComponent();
        Title = _presentation.WindowTitle;
        ShowInTaskbar = !_presentation.UseTray;
        _themeController = new WindowThemeController(this, Resources.MergedDictionaries[1],
            new WindowsPreviewSystemTheme(), () =>
            {
                SettingsMenu.IsOpen = false;
                repositoryList.CloseContextMenu();
            }, ReportThemeError);
        SettingsMenu.Resources.MergedDictionaries.Add(Resources);
        _themeController.SetTheme(_appSettingsService.Theme);
        quickFilterBar.Initialize(_quickFilterBarViewModel);
        repositoryList.Initialize(_repositoryListViewModel);
        repositoryList.ContextMenuLoadingIndicatorDelayMilliseconds = _appSettingsService.ContextMenuLoadingIndicatorDelayMilliseconds;

        SetAcrylicWindowStyle(this, AcrylicWindowStyle.None);

        // Configure acrylic behavior based on environment variable.
        switch (_acrylicBehavior)
        {
            case AcrylicBehavior.Disabled:
                AcrylicWindow.SetEnabled(this, false);
                break;
            case AcrylicBehavior.AlwaysOn:
                AcrylicWindow.SetEnabled(this, true);
                break;
            case AcrylicBehavior.Legacy:
            default:
                // Keep existing behavior.
                break;
        }

        Loaded += (_, _) =>
        {
            // In legacy mode we keep the old behavior: disable acrylic during resize.
            if (_acrylicBehavior != AcrylicBehavior.Legacy)
            {
                return;
            }

            if (PresentationSource.FromVisual(this) is HwndSource hwndSource)
            {
                hwndSource.AddHook(ResizeHook);
            }
        };
    }

    private const int WM_ENTERSIZEMOVE = 0x0231;
    private const int WM_EXITSIZEMOVE = 0x0232;

    private IntPtr ResizeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // Only apply the resize behavior in legacy mode; in other modes we leave
        // acrylic either always off or always on.
        if (_acrylicBehavior != AcrylicBehavior.Legacy)
        {
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WM_ENTERSIZEMOVE:
                AcrylicWindow.SetEnabled(this, false);
                break;
            case WM_EXITSIZEMOVE:
                AcrylicWindow.SetEnabled(this, true);
                break;
        }

        return IntPtr.Zero;
    }

    private void UpdateNoRepositoriesVisibility()
    {
        // Show "no repositories" only when the store is truly empty (not just filtered to zero results).
        var hasRepositories = _store.Count > 0;
        Dispatcher.InvokeAsync(() =>
            tbNoRepositories.Visibility = hasRepositories ? Visibility.Hidden : Visibility.Visible);
    }

    // Generates the context menu once for a real repository so the first user-triggered open
    // does not pay the one-time JIT/initialization cost of the Scriban evaluation pipeline.
    private void WarmupContextMenu()
    {
        RepositoryInfo? info = _store.Items.FirstOrDefault();
        if (info == null)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                var repository = new RepositoryInfoAdapter(info);
                await foreach (var _ in _userMenuActionFactory.CreateMenuAsync(repository).ConfigureAwait(false))
                {
                    // Enumerate fully to warm the evaluation path; results are intentionally discarded.
                }

                _logger.LogDebug("Context menu warmup completed");
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Context menu warmup failed");
            }
        });
    }

    protected override async void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        ShowUpdateIfAvailable();

        txtFilter.Focus();
        txtFilter.SelectAll();

        if (!_monitorService.IsStalenessCheckRunning)
        {
            Task.Run(() => _monitorService.RemoveStaleRepositories());
        }

        // Await so the UI (incl. context menu actions) is based on current git refs.
        await _monitorService.RefreshAllAsync();
    }

    protected override void OnDeactivated(EventArgs e)
    {
        base.OnDeactivated(e);

        if (_closeOnDeactivate)
        {
            HideWindow();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isShuttingDown || !_presentation.UseTray)
        {
            base.OnClosing(e);
            return;
        }

        e.Cancel = true;
        HideWindow();
    }

    protected override void OnClosed(EventArgs e)
    {
        _isShuttingDown = true;
        _themeController.Dispose();
        _disposables.Dispose();
        base.OnClosed(e);
    }

    public void Shutdown()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;
        Close();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);

        if (e.Key != Key.Escape)
        {
            return;
        }

        var isFilterActive = txtFilter.IsFocused && !string.IsNullOrEmpty(txtFilter.Text);
        if (!isFilterActive)
        {
            HideWindow();
        }
    }

    /// <summary>
    /// Hides the window. When REPOM_HIDE_OFFSCREEN=1, moves the window off-screen instead of
    /// calling <see cref="Window.Hide"/> so the DWM acrylic composition stays alive and avoids
    /// a white flash on re-show.
    /// </summary>
    private void HideWindow()
    {
        _windowShown = false;
        if (!_presentation.UseTray)
        {
            Close();
            return;
        }

        if (_useOffScreenHide)
        {
            Left = -99999;
            Top = -99999;
        }
        else
        {
            Hide();
        }
    }

    public void SetReady()
    {
        Dispatcher.Invoke(() =>
        {
            var orderingsViewModel = new OrderingsViewModel(_repositoryComparerManager, _threadDispatcher);
            var queryParsersViewModel = new QueryParsersViewModel(_repositoryFilteringManager, _threadDispatcher);
            var filterViewModel = new FiltersViewModel(_repositoryFilteringManager, _threadDispatcher);
            var pluginsViewModel = new PluginCollectionViewModel(_moduleManager);
            var quickFilterCommands = new MainWindowQuickFilterCommands(
                _quickFilterBarViewModel.SaveSearchTextCommand,
                _quickFilterBarViewModel.AddTagCommand);

            DataContext = new MainWindowViewModel(
                _appSettingsService,
                orderingsViewModel,
                queryParsersViewModel,
                filterViewModel,
                pluginsViewModel,
                new HelpViewModel(_translationService),
                quickFilterCommands);
            SettingsMenu.DataContext = DataContext; // this is out of the visual tree
            ((MainWindowViewModel)DataContext).PropertyChanged += AppearanceSettings_Changed;

            var uiScheduler = new SynchronizationContextScheduler(SynchronizationContext.Current!);

            // Subscribe to scan state
            var scanSubscription = _monitorService.IsScanning
                .ObserveOn(uiScheduler)
                .Subscribe(isScanning => ShowScanningState(isScanning));
            _disposables.Add(scanSubscription);

            // --- DynamicData pipeline: filter & sort on background, bind on UI ---
            _filterTextSubject = new BehaviorSubject<string>(string.Empty);
            _disposables.Add(_filterTextSubject);

            var quickFilterChanged = Observable.FromEventPattern(
                    h => _quickFilterBarViewModel.FilterStateChanged += h,
                    h => _quickFilterBarViewModel.FilterStateChanged -= h)
                .Select(_ => System.Reactive.Unit.Default)
                .StartWith(System.Reactive.Unit.Default);

            var baseFilterObservable = _repositoryFilteringManager.CreateFilterObservable(
                _filterTextSubject.Throttle(TimeSpan.FromMilliseconds(200)).DistinctUntilChanged());

            // Combine the existing filter with quick filters
            var filterObservable = baseFilterObservable
                .CombineLatest(quickFilterChanged, (basePredicate, _) =>
                {
                    var quickQuery = _quickFilterBarViewModel.GetCombinedActiveQuery();
                    if (quickQuery == null)
                    {
                        return basePredicate;
                    }

                    return (RepositoryViewModel vm) => basePredicate(vm) && _repositoryMatcher.Matches(vm.Repository, quickQuery);
                });

            var viewModels = _store.Connect()
                .TransformWithInlineUpdate(
                    info => new RepositoryViewModel(info, _favoriteService, _monitoringService, _monitoringEvents),
                    (existingVm, updatedInfo) => existingVm.Update(updatedInfo))
                .DisposeMany();

            var rows = new ObservableCollection<RepositoryViewModel>();
            _repositoryListViewModel.ItemsSource = rows;
            var visibilityChanged = Observable.FromEventPattern(
                                                  h => _repositoryListViewModel.FamilyVisibilityChanged += h,
                                                  h => _repositoryListViewModel.FamilyVisibilityChanged -= h)
                                              .Select(_ => System.Reactive.Unit.Default)
                                              .Merge(Observable.FromEventPattern<PropertyChangedEventHandler, PropertyChangedEventArgs>(
                                                                   h => ((MainWindowViewModel)DataContext).PropertyChanged += h,
                                                                   h => ((MainWindowViewModel)DataContext).PropertyChanged -= h)
                                                               .Where(change => change.EventArgs.PropertyName == nameof(MainWindowViewModel.EnableWorktrees))
                                                               .Select(_ => System.Reactive.Unit.Default))
                                              .StartWith(System.Reactive.Unit.Default);
            
            var filterState = filterObservable.CombineLatest(_filterTextSubject, (predicate, text) =>
                (predicate, isFiltering: !string.IsNullOrWhiteSpace(text)
                                         || _quickFilterBarViewModel.GetCombinedActiveQuery() != null
                                         || _repositoryFilteringManager.HasConfiguredFilter));
            
            var bindSubscription = viewModels
                                   .Batch(TimeSpan.FromMilliseconds(200))
                                   .ObserveOn(uiScheduler)
                                   .ToCollection()
                                   .CombineLatest(filterState, (items, filter) => (items, filter))
                                   .CombineLatest(_repositoryComparerManager.SortObservable, (state, comparer) => (state.items, state.filter, comparer))
                                   .CombineLatest(visibilityChanged, (state, _) => state)
                                   .ObserveOn(uiScheduler)
                                   .Subscribe(state =>
                                       {
                                           var desired = _appSettingsService.EnableWorktrees
                                               ? WorktreeFamilyProjection.Create(state.items, state.filter.predicate, state.comparer, state.filter.isFiltering)
                                               : state.items.Where(item => !item.IsWorktree && state.filter.predicate(item))
                                                      .OrderBy(item => item, state.comparer).ToArray();
                        
                                           for (int i = rows.Count - 1; i >= 0; i--)
                                           {
                                               if (!desired.Contains(rows[i]))
                                               {
                                                   rows.RemoveAt(i);
                                               }
                                           }

                                           for (int i = 0; i < desired.Count; i++)
                                           {
                                               int index = rows.IndexOf(desired[i]);

                                               if (index < 0)
                                               {
                                                   rows.Insert(i, desired[i]);
                                               }
                                               else if (index != i)
                                               {
                                                   rows.Move(index, i);
                                               }
                                           }
                                       });
            _disposables.Add(bindSubscription);

            // Track whether we have any repositories at all (unfiltered count)
            var countSubscription = _store.Connect()
                .Subscribe(_ => UpdateNoRepositoriesVisibility());
            _disposables.Add(countSubscription);

            // Warm up the context-menu evaluation path once, in the background, using the first
            // discovered repository so the first real menu open is fast (JITs the Scriban evaluation).
            var menuWarmupSubscription = _store.Connect()
                .Where(_ => _store.Count > 0)
                .Take(1)
                .ObserveOn(Scheduler.Default)
                .Subscribe(_ => WarmupContextMenu());
            _disposables.Add(menuWarmupSubscription);

            PlaceFormByTaskBarLocation();

            loadingOverlay.Visibility = Visibility.Collapsed;
            AnimateWindowAppearance();
        });
    }

    private BehaviorSubject<string>? _filterTextSubject;

    public void ShowAndActivate()
    {
        Dispatcher.Invoke(() =>
            {
                bool wasHidden = !_windowShown;
                Opacity = 0;
                PlaceFormByTaskBarLocation();
                Show();
                _windowShown = true;
                Activate();
                if (wasHidden && _windowShown)
                {
                    Shown?.Invoke(this, EventArgs.Empty);
                }

                txtFilter.Focus();
                txtFilter.SelectAll();
                AnimateWindowAppearance();
            });
    }

    private void ReportThemeError(Exception? exception)
    {
        if (exception == null)
        {
            AppearanceFeedback.Visibility = Visibility.Collapsed;
            return;
        }

        _logger.LogError(exception, "Cannot read the Windows app theme");
        AppearanceFeedback.Text = string.Format(_translationService.Translate("WorktreePreviewThemeError"), exception.Message);
        AppearanceFeedback.Visibility = Visibility.Visible;
    }

    private async void AppearanceSettings_Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.Theme))
        {
            _themeController.SetTheme(_appSettingsService.Theme);
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.EnableAnimations) && !_appSettingsService.EnableAnimations)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 1;
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.EnableWorktrees))
        {
            _monitorService.CancelAllScans();
            await ScanRepositoriesAsync();
        }
    }

    private void AnimateWindowAppearance()
    {
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        if (_appSettingsService.EnableAnimations)
        {
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
        }
    }

    private void HelpButton_Click(object sender, RoutedEventArgs e)
    {
        transitionerMain.SelectedIndex = transitionerMain.SelectedIndex == 0 ? 1 : 0;
    }

    private void MenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (MenuButton.ContextMenu != null)
        {
            MenuButton.ContextMenu.IsOpen = true;
        }
    }

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isScanning)
        {
            _monitorService.CancelAllScans();
            ScanMenuItem.Header = _translationService.Translate("Stopping");
            ScanMenuItem.IsEnabled = false;
        }
        else
        {
            await ScanRepositoriesAsync();
        }
    }

    private async void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        _monitorService.CancelAllScans();
        _store.Clear();
        await ScanRepositoriesAsync();
    }

    private async Task ScanRepositoriesAsync()
    {
        try
        {
            await _monitorService.ScanAsync();
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogDebug(ex, "Repository scan cancelled");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Repository scan failed");
        }
    }

    private void ResetIgnoreRulesButton_Click(object sender, RoutedEventArgs e)
    {
        _repositoryIgnoreStore.Reset();
    }

    private void CustomizeContextMenu_Click(object sender, RoutedEventArgs e)
    {
        var directoryName = _appDataPathProvider.AppDataPath;

        if (!_fileSystem.Directory.Exists(directoryName))
        {
            return;
        }

        Process.Start(new ProcessStartInfo(directoryName)
            {
                UseShellExecute = true,
            });
    }

    private void UpdateButton_Click(object sender, RoutedEventArgs e)
    {
        var hasLink = !string.IsNullOrWhiteSpace(_applicationUpdate.AvailableUpdate);
        if (hasLink)
        {
            Navigate(_applicationUpdate.AvailableUpdate!);
        }
    }

    private void StarButton_Click(object sender, RoutedEventArgs e)
    {
        Navigate("https://github.com/coenm/RepoM");
    }

    private void FollowButton_Click(object sender, RoutedEventArgs e)
    {
        Navigate("https://twitter.com/Waescher");
    }

    private void SponsorButton_Click(object sender, RoutedEventArgs e)
    {
        Navigate("https://github.com/sponsors/awaescher");
    }

    private static void Navigate(string url)
    {
        Process.Start(new ProcessStartInfo(url)
            {
                UseShellExecute = true,
            });
    }

    private void PlaceFormByTaskBarLocation()
    {
        Point position = GetTopLeftPlaceFormByTaskBarLocation(
            SystemParameters.WorkArea,
            Height,
            Width,
            Screen.PrimaryScreen);
        Left = position.X;
        Top = position.Y;
    }

    private static Point GetTopLeftPlaceFormByTaskBarLocation(Rect workArea, double height, double width, Screen? primaryScreen)
    {
        var topY = workArea.Top;
        var bottomY = workArea.Height - height;
        var leftX = workArea.Left;
        var rightX = workArea.Width - width;

        return TaskBarLocator.GetTaskBarLocation(primaryScreen) switch
            {
                TaskBarLocator.TaskBarLocation.Top => new Point(rightX, topY),
                TaskBarLocator.TaskBarLocation.Left => new Point(leftX, bottomY),
                TaskBarLocator.TaskBarLocation.Bottom or TaskBarLocator.TaskBarLocation.Right => new Point(rightX, bottomY),
                _ => new Point(rightX, bottomY),
            };
    }

    private void ShowUpdateIfAvailable()
    {
        var updateHint = _translationService.Translate("Update hint", _applicationUpdate.AvailableUpdate ?? "?.?");

        UpdateButton.Visibility = _applicationUpdate.AvailableUpdate == null ? Visibility.Hidden : Visibility.Visible;
        UpdateButton.ToolTip = _applicationUpdate.AvailableUpdate == null ? "" : updateHint;
        UpdateButton.Tag = _applicationUpdate.AvailableUpdate;

        var parent = (Grid)UpdateButton.Parent;
        parent.ColumnDefinitions[Grid.GetColumn(UpdateButton)].Width = _applicationUpdate.AvailableUpdate == null ? new GridLength(0) : GridLength.Auto;
    }

    private void ShowScanningState(bool isScanning)
    {
        _logger.LogInformation("UI scan state changed: IsScanning = {IsScanning}", isScanning);
        _isScanning = isScanning;
        ScanMenuItem.IsEnabled = true;
        ScanMenuItem.Header = isScanning
            ? _translationService.Translate("StopScanning")
            : _translationService.Translate("ScanComputer");
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (e.Key == Key.F && Keyboard.IsKeyDown(Key.LeftCtrl))
        {
            txtFilter.Focus();
            txtFilter.SelectAll();
        }

        if (e.Key == Key.Down && txtFilter.IsFocused)
        {
            repositoryList.FocusList();
        }

        // show/hide the titlebar to move the window for screenshots, for example
        if (e.Key == Key.F11)
        {
            AcrylicWindowStyle currentStyle = GetAcrylicWindowStyle(this);
            AcrylicWindowStyle newStyle = currentStyle == AcrylicWindowStyle.None
                ? AcrylicWindowStyle.Normal
                : AcrylicWindowStyle.None;
            SetAcrylicWindowStyle(this, newStyle);
        }

        // keep window open on deactivate to make screenshots, for example
        if (e.Key == Key.F12)
        {
            _closeOnDeactivate = !_closeOnDeactivate;
        }
    }

    private void OnTxtFilterTextChanged(object? sender, TextChangedEventArgs e)
    {
        _filterTextSubject?.OnNext(txtFilter.Text.Trim());
    }

    private void TxtFilter_Finish(object sender, EventArgs e)
    {
        repositoryList.FocusFirstItem();
    }

    public bool IsShown => Visibility == Visibility.Visible && IsActive && (!_useOffScreenHide || Left > -99000);

    private static AcrylicBehavior GetAcrylicBehavior()
    {
        string? value = Environment.GetEnvironmentVariable("REPOM_ACRYLIC_MODE");

        return value switch
        {
            "0" => AcrylicBehavior.Disabled,
            "1" => AcrylicBehavior.AlwaysOn,
            _ => AcrylicBehavior.Legacy,
        };
    }
}
