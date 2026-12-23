namespace RepoM.Core.Repositories;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using DynamicData;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Reactive.Threading.Tasks;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Monitoring;
using RepoM.Core.Repositories.Persistence;
using RepoM.Core.Repositories.Reading;
using RepoM.Core.Repositories.Scanning;
using RepoM.Core.Repositories.Store;
using RepoM.Core.Repositories.Watching;

public sealed class RepositoryMonitorService : IRepositoryMonitorService
{
    private readonly IRepositoryScanner _scanner;
    private readonly IRepositoryWatcher _watcher;
    private readonly IRepositoryInfoReader _reader;
    private readonly IRepositoryStore _store;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly Func<IEnumerable<string>> _pathProvider;
    private readonly IRepositoryMonitoringService _monitoringState;
    private readonly IRepositoryMonitoringEvents _monitoringEvents;
    private readonly IRepositorySnapshotStore _snapshotStore;
    private readonly RepositoryMonitorServiceConfiguration _configuration;
    private readonly TimeSpan _scanInterval;
    private readonly TimeSpan _snapshotSaveDebounce;
    private readonly Lock _scanLock = new();
    private readonly SemaphoreSlim _familyScanGate = new(1, 1);
    private readonly ISubject<Unit> _familyRescans = Subject.Synchronize(new Subject<Unit>());
    private CompositeDisposable? _subscriptions;
    private CancellationTokenSource _scanCts = new();
    private bool _disposed;

    private readonly Lock _repoWatcherLock = new();
    private readonly Dictionary<string, IDisposable> _repoWatcherSubscriptions = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _refreshLock = new();
    private readonly Dictionary<string, PendingRefresh> _pendingRefreshes = new(StringComparer.OrdinalIgnoreCase);

    public RepositoryMonitorService(
        IRepositoryScanner scanner,
        IRepositoryWatcher watcher,
        IRepositoryInfoReader reader,
        IRepositoryStore store,
        IFileSystem fileSystem,
        Func<IEnumerable<string>> pathProvider,
        IRepositoryMonitoringService monitoringState,
        IRepositoryMonitoringEvents monitoringEvents,
        IRepositorySnapshotStore snapshotStore,
        RepositoryMonitorServiceConfiguration configuration,
        ILogger logger)
    {
        _scanner = scanner ?? throw new ArgumentNullException(nameof(scanner));
        _watcher = watcher ?? throw new ArgumentNullException(nameof(watcher));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _pathProvider = pathProvider ?? throw new ArgumentNullException(nameof(pathProvider));
        _monitoringState = monitoringState ?? throw new ArgumentNullException(nameof(monitoringState));
        _monitoringEvents = monitoringEvents ?? throw new ArgumentNullException(nameof(monitoringEvents));
        _snapshotStore = snapshotStore ?? throw new ArgumentNullException(nameof(snapshotStore));
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _scanInterval = TimeSpan.FromMinutes(30);
        _snapshotSaveDebounce = _configuration.SnapshotSaveDebounceInterval;
    }

    public IRepositoryStore Store => _store;

    public IObservable<bool> IsScanning => _scanner.IsScanning;

    public async Task StartAsync()
    {
        var ctNone = CancellationToken.None; // this method does not support cancellation
        _logger.LogInformation("RepositoryMonitorService starting");
        
        IReadOnlyList<RepositoryInfo> snapshot = await _snapshotStore.LoadAsync(ctNone).ConfigureAwait(false);
        snapshot = FilterSnapshot(snapshot);
        _store.AddOrUpdateRange(snapshot);

        _subscriptions = new CompositeDisposable
            {
                CreateSnapshotSaveSubscription(),
                CreateDiscoveryWatchSubscription(),
                CreateFamilyRescanSubscription(),
                CreateRepoWatcherSetupSubscription(),
            };

        // React to monitoring state changes: add/remove watchers dynamically.
        _monitoringEvents.MonitoringChanged += OnMonitoringStateChanged;

        _subscriptions.Add(CreateInitialScanSubscription());

        // Periodic scan — only refreshes actively monitored repositories.
        if (_scanInterval > TimeSpan.Zero)
        {
            _subscriptions.Add(CreatePeriodicSubscription());
        }

        _subscriptions.Add(CreateStalenessSubscription());

        _logger.LogInformation("RepositoryMonitorService started");
    }

    private IDisposable CreateStalenessSubscription()
    {
        // Periodic staleness check (every 60 seconds)
        return Observable
               .Interval(TimeSpan.FromSeconds(60))
               .Subscribe(_ => RemoveStaleRepositories());

    }

    private IDisposable CreatePeriodicSubscription()
    {
        return Observable
           .Interval(_scanInterval)
           .SelectMany(_ =>
               {
                   CancellationToken token;
                   lock (_scanLock)
                   {
                       token = _scanCts.Token;
                   }

                   return _configuration.EnableWorktrees
                       ? CreateScanPipeline(token)
                       : CreateMonitoredRefreshPipeline(token);
               })
           .Subscribe(
               _ => { },
               ex => _logger.LogError(ex, "Error during periodic scan"));

    }

    private IDisposable CreateInitialScanSubscription()
    {
        return CreateScanPipeline(_scanCts.Token)
            .Subscribe(
                _ => { },
                ex => _logger.LogError(ex, "Error during initial scan"),
                () => _logger.LogInformation("Initial scan completed"));
        
    }

    private IDisposable CreateRepoWatcherSetupSubscription()
    {
        // Start filesystem watching for real-time detection.
        // Only set up watchers for repositories that are actively monitored.
        return _store
           .Connect()
           .Subscribe(changeSet =>
               {
                   foreach (var change in changeSet)
                   {
                       if (change.Reason == ChangeReason.Remove)
                       {
                           if (change.Previous.HasValue)
                           {
                               RemoveRepoWatcher(change.Previous.Value);
                           }

                           continue;
                       }

                       if (_monitoringState.IsMonitored(change.Current.SafePath))
                       {
                           EnsureRepoWatcher(change.Current);
                       }
                   }
               }, ex => _logger.LogError(ex, "Error in repository watcher setup"));
    }

    private IDisposable CreateSnapshotSaveSubscription()
    {
        return _store
           .Connect()
           .Throttle(_snapshotSaveDebounce)
           .SelectMany(_ => Observable.FromAsync(token => _snapshotStore.SaveAsync(_store.Items, token)))
           .Subscribe(
               _ => { },
               ex => _logger.LogError(ex, "Could not save repository snapshot"));
    }

    private IDisposable CreateDiscoveryWatchSubscription()
    {
        // Root-level watching is used for detecting newly created / changed repositories.
        // It also keeps our behavior consistent with the previous contract where the
        // watcher receives the configured search roots.
        return _watcher
            .Watch(_pathProvider())
            .Subscribe(
                OnRepositoryChangeDetected,
                ex => _logger.LogError(ex, "Error in repository watcher"));
    }

    private IDisposable CreateFamilyRescanSubscription()
    {
        return _familyRescans
           .Throttle(TimeSpan.FromSeconds(1))
           .Where(_ => _configuration.EnableWorktrees)
           .Select(_ => Observable.FromAsync(ScanAsync)
              .Catch<Unit, Exception>(ex =>
                  {
                      _logger.LogError(ex, "Error rescanning worktree families");
                      return Observable.Empty<Unit>();
                  }))
           .Concat()
           .Subscribe();
    }

    /// <summary>
    /// Activates monitoring for a repository. Sets it as monitored and ensures
    /// a file system watcher is started.
    /// </summary>
    public void ActivateMonitoring(string safePath)
    {
        _monitoringState.SetMonitored(safePath, true);
    }

    /// <summary>
    /// Deactivates monitoring for a repository. Removes the file system watcher.
    /// </summary>
    public void DeactivateMonitoring(string safePath)
    {
        _monitoringState.SetMonitored(safePath, false);
    }

    private void OnMonitoringStateChanged(string safePath, bool monitored)
    {
        var existing = _store.Lookup(safePath);
        if (!existing.HasValue)
        {
            return;
        }

        if (monitored)
        {
            EnsureRepoWatcher(existing.Value);
        }
        else
        {
            RemoveRepoWatcher(existing.Value);
        }
    }

    private void EnsureRepoWatcher(RepositoryInfo? repo)
    {
        if (repo is null)
        {
            return;
        }

        var safePath = repo.SafePath;
        lock (_repoWatcherLock)
        {
            if (_repoWatcherSubscriptions.ContainsKey(safePath))
            {
                return;
            }
        }

        if (!TryResolveGitDir(repo.Path, out var gitDirPath))
        {
            return;
        }

        var repoPath = repo.Path;
        var subscription = _watcher
            .Watch([gitDirPath, ])
            .Subscribe(
                changeEvent => OnRepositoryChangeDetected(
                    changeEvent with { Path = repoPath, }),
                ex => _logger.LogError(ex, "Error in repository watcher"));

        lock (_repoWatcherLock)
        {
            // Re-check in case we raced.
            if (!_repoWatcherSubscriptions.TryAdd(safePath, subscription))
            {
                subscription.Dispose();
                return;
            }
        }

        _subscriptions?.Add(subscription);
    }

    private void RemoveRepoWatcher(RepositoryInfo? repo)
    {
        if (repo is null)
        {
            return;
        }

        lock (_repoWatcherLock)
        {
            if (_repoWatcherSubscriptions.TryGetValue(repo.SafePath, out IDisposable? subscription))
            {
                subscription.Dispose();
                _repoWatcherSubscriptions.Remove(repo.SafePath);
            }
        }
    }

    private bool TryResolveGitDir(string repoRootPath, out string gitDirPath)
    {
        gitDirPath = string.Empty;

        // Normal clone:
        //   <repo>/.git/HEAD
        var candidateDir = _fileSystem.Path.Combine(repoRootPath, ".git");
        if (_fileSystem.Directory.Exists(candidateDir))
        {
            gitDirPath = candidateDir;
            return true;
        }

        // Worktree-style:
        //   <worktree>/.git is a file containing: gitdir: <path>
        //   (the <path> can be relative to the worktree root)
        if (!_fileSystem.File.Exists(candidateDir))
        {
            return false;
        }

        try
        {
            var lines = _fileSystem.File.ReadAllLines(candidateDir);
            var gitDirLine = lines.FirstOrDefault(l =>
                l.TrimStart().StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase));

            if (gitDirLine is null)
            {
                return false;
            }

            var value = gitDirLine.Split(':', 2)[1].Trim();
            value = value.Trim('\"', '\'');

            if (!Path.IsPathRooted(value))
            {
                value = Path.GetFullPath(Path.Combine(repoRootPath, value));
            }

            if (!_fileSystem.Directory.Exists(value))
            {
                return false;
            }

            gitDirPath = value;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public Task StopAsync()
    {
        _logger.LogInformation("RepositoryMonitorService stopping");

        _monitoringEvents.MonitoringChanged -= OnMonitoringStateChanged;
        _subscriptions?.Dispose();
        _subscriptions = null;

        // Persist the current set of repositories so the next startup can show them instantly.
        SaveSnapshotAsync().GetAwaiter().GetResult();

        _logger.LogInformation("RepositoryMonitorService stopped");
        return Task.CompletedTask;
    }

    public void CancelAllScans()
    {
        _logger.LogInformation("Cancelling all active scans");
        lock (_scanLock)
        {
            _scanCts.Cancel();
            _scanCts.Dispose();
            _scanCts = new CancellationTokenSource();
        }
    }

    public Task ScanAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Manual scan triggered");

        CancellationTokenSource linkedCts;
        lock (_scanLock)
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _scanCts.Token);
        }

        CancellationToken linkedToken = linkedCts.Token;
        var tcs = new TaskCompletionSource();

        var subscription = CreateScanPipeline(linkedToken)
            .Subscribe(
                _ => { },
                ex =>
                {
                    _logger.LogError(ex, "Error during manual scan");
                    tcs.TrySetException(ex);
                    linkedCts.Dispose();
                },
                () =>
                {
                    _logger.LogInformation("Manual scan completed");
                    tcs.TrySetResult();
                    linkedCts.Dispose();
                });

        linkedToken.Register(() =>
        {
            subscription.Dispose();
            tcs.TrySetCanceled(CancellationToken.None);
        });

        return tcs.Task;
    }

    private IObservable<RepositoryInfo> CreateScanPipeline(CancellationToken ct = default)
    {
        if (_configuration.EnableWorktrees)
        {
            return CreateWorktreeScanPipeline(ct);
        }

        return _scanner
            .Scan(_pathProvider(), ct)
            .SelectMany(path => Observable.FromAsync(async token =>
            {
                // Publish a lightweight entry immediately so newly discovered repositories show up
                // in the list right away, before the expensive git status read completes.
                var safePath = NormalizeToSafePath(path);
                var addedStub = TryPublishDiscoveredStub(path, safePath);

                RepositoryInfo? repo = await _reader.ReadAsync(path, token).ConfigureAwait(false);
                if (repo == null)
                {
                    // The read failed; drop the stub we optimistically added to avoid a phantom entry.
                    if (addedStub)
                    {
                        _store.Remove(safePath);
                    }

                    return null;
                }

                repo.LastSeen = DateTimeOffset.UtcNow;
                return repo;
            }))
            .Where(repo => repo != null)
            .Select(repo => repo!)
            .Buffer(TimeSpan.FromMilliseconds(250), 25)
            .Where(batch => batch.Count > 0)
            .Do(batch => _store.AddOrUpdateRange(batch))
            .SelectMany(batch => batch);
    }

    private RepositoryInfo[] FilterSnapshot(IReadOnlyList<RepositoryInfo> snapshot)
    {
        if (!_configuration.EnableWorktrees)
        {
            return snapshot
                .Where(repository => repository.WorktreePrimaryPath == null && !HasGitFile(repository.Path))
                .Select(repository =>
                    {
                        repository.WorktreePaths = [];
                        return repository;
                    })
                .ToArray();
        }

        var resolver = _configuration.FamilyResolver!;
        var roots = _pathProvider().ToArray();
        var eligible = snapshot.Where(repository => resolver.IsEligible(repository.Path, roots)
            && (repository.WorktreePrimaryPath != null || !HasGitFile(repository.Path))).ToArray();
        var known = eligible.Select(repository => NormalizeToSafePath(repository.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return eligible
            .Where(repository =>
                {
                    var primary = repository.WorktreePrimaryPath;
                    return primary == null || (known.Contains(NormalizeToSafePath(primary)) && resolver.IsEligible(primary, roots));
                })
            .Select(repository =>
                {
                    repository.WorktreePaths = repository.WorktreePaths
                        .Where(path => known.Contains(NormalizeToSafePath(path)) && resolver.IsEligible(path, roots))
                        .ToArray();
                    return repository;
                })
            .ToArray();
    }

    private bool HasGitFile(string repositoryPath)
    {
        return _fileSystem.File.Exists(_fileSystem.Path.Combine(repositoryPath, ".git"));
    }

    private IObservable<RepositoryInfo> CreateWorktreeScanPipeline(CancellationToken ct)
    {
        return Observable.FromAsync(async token =>
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
            await _familyScanGate.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            try
            {
                return await CreateWorktreeScanCore(linkedCts.Token).ToList().ToTask(linkedCts.Token).ConfigureAwait(false);
            }
            finally
            {
                _familyScanGate.Release();
            }
        }).SelectMany(repositories => repositories);
    }

    private IObservable<RepositoryInfo> CreateWorktreeScanCore(CancellationToken ct)
    {
        var roots = _pathProvider().ToArray();
        var resolver = _configuration.FamilyResolver!;

        return _scanner.Scan(roots, ct)
            .SelectMany(path => Observable.FromAsync(token => ReadScannedRepositoryAsync(path, ct, token)))
            .Where(repository => repository != null)
            .Select(repository => repository!)
            .ToList()
            .SelectMany(repositories => ResolveAndPublishWorktreeFamiliesAsync(repositories, roots, resolver, ct));
    }

    private async Task<RepositoryInfo?> ReadScannedRepositoryAsync(string path, CancellationToken scanToken, CancellationToken observableToken)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(scanToken, observableToken);
        RepositoryInfo? repository = await _reader.ReadAsync(path, linkedCts.Token).ConfigureAwait(false);
        linkedCts.Token.ThrowIfCancellationRequested();
        if (repository == null && _store.Lookup(NormalizeToSafePath(path)).HasValue)
        {
            throw new InvalidOperationException($"Could not read previously discovered repository '{path}'.");
        }

        repository?.LastSeen = DateTimeOffset.UtcNow;
        return repository;
    }

    private IObservable<RepositoryInfo> ResolveAndPublishWorktreeFamiliesAsync(
        IList<RepositoryInfo> repositories,
        IReadOnlyList<string> roots,
        IRepositoryFamilyResolver resolver,
        CancellationToken scanToken)
    {
        return Observable.FromAsync(async observableToken =>
        {
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(scanToken, observableToken);
            linkedCts.Token.ThrowIfCancellationRequested();
            var candidates = repositories.Where(repository => resolver.IsEligible(repository.Path, roots)).ToArray();
            IReadOnlyList<RepositoryFamily> families = await resolver.ResolveAsync(candidates, linkedCts.Token).ConfigureAwait(false);
            linkedCts.Token.ThrowIfCancellationRequested();

            var byPath = CreateCandidateLookup(candidates);
            var results = BuildWorktreeFamilyResults(families, byPath);
            linkedCts.Token.ThrowIfCancellationRequested();

            _store.AddOrUpdateRange(results);
            RemoveIneligibleCachedWorktrees(results, roots, resolver);
            return results;
        }).SelectMany(results => results);
    }

    private static Dictionary<string, RepositoryInfo> CreateCandidateLookup(IEnumerable<RepositoryInfo> candidates)
    {
        var byPath = new Dictionary<string, RepositoryInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (RepositoryInfo candidate in candidates)
        {
            byPath[NormalizeToSafePath(candidate.Path)] = candidate;
        }

        return byPath;
    }

    private static List<RepositoryInfo> BuildWorktreeFamilyResults(
        IReadOnlyList<RepositoryFamily> families,
        Dictionary<string, RepositoryInfo> byPath)
    {
        var results = new List<RepositoryInfo>();
        foreach (RepositoryFamily family in families)
        {
            if (!byPath.TryGetValue(NormalizeToSafePath(family.PrimaryPath), out RepositoryInfo? primary))
            {
                throw new InvalidOperationException($"Worktree family primary '{family.PrimaryPath}' was not scanned.");
            }

            var paths = family.WorktreePaths.ToArray();
            primary.WorktreePrimaryPath = null;
            primary.WorktreePaths = paths;
            results.Add(primary);
            AddWorktreesToFamilyResults(paths, primary, byPath, results);
        }

        return results;
    }

    private static void AddWorktreesToFamilyResults(
        IEnumerable<string> paths,
        RepositoryInfo primary,
        Dictionary<string, RepositoryInfo> byPath,
        List<RepositoryInfo> results)
    {
        foreach (var path in paths)
        {
            if (!byPath.TryGetValue(NormalizeToSafePath(path), out RepositoryInfo? worktree))
            {
                throw new InvalidOperationException($"Worktree '{path}' was not scanned.");
            }

            worktree.WorktreePrimaryPath = Path.TrimEndingDirectorySeparator(primary.Path);
            worktree.WorktreePaths = primary.WorktreePaths;
            results.Add(worktree);
        }
    }

    private void RemoveIneligibleCachedWorktrees(
        IReadOnlyCollection<RepositoryInfo> results,
        IReadOnlyList<string> roots,
        IRepositoryFamilyResolver resolver)
    {
        var resultPaths = results.Select(repository => repository.SafePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (RepositoryInfo existing in _store.Items)
        {
            if (existing.WorktreePrimaryPath != null
                && (!resultPaths.Contains(existing.SafePath)
                    || !resolver.IsEligible(existing.Path, roots)
                    || !resolver.IsEligible(existing.WorktreePrimaryPath, roots)))
            {
                _store.Remove(existing.SafePath);
            }
        }
    }

    private void PreserveWorktreeMetadata(RepositoryInfo repository)
    {
        if (!_configuration.EnableWorktrees)
        {
            return;
        }

        var existing = _store.Lookup(repository.SafePath);
        if (!existing.HasValue)
        {
            return;
        }

        repository.WorktreePrimaryPath = existing.Value.WorktreePrimaryPath;
        repository.WorktreePaths = existing.Value.WorktreePaths;
    }

    /// <summary>
    /// Adds a minimal, status-less repository entry to the store so it becomes visible immediately.
    /// Returns <c>true</c> when a new stub was added; <c>false</c> when the repository was already known
    /// (e.g. loaded from the snapshot or a previous scan) and must not be downgraded.
    /// </summary>
    private bool TryPublishDiscoveredStub(string discoveredPath, string safePath)
    {
        if (_store.Lookup(safePath).HasValue)
        {
            return false;
        }

        var repoRoot = GetRepositoryRoot(discoveredPath);
        var now = DateTimeOffset.UtcNow;
        var stub = new RepositoryInfo
        {
            Path = repoRoot,
            SafePath = safePath,
            Name = _fileSystem.Path.GetFileName(repoRoot),
            LastSeen = now,
            LastUpdated = DateTimeOffset.MinValue,
        };

        _store.AddOrUpdate(stub);
        return true;
    }

    private static string GetRepositoryRoot(string path)
    {
        var normalized = path.Replace('\\', '/');
        var gitIndex = normalized.IndexOf("/.git/", StringComparison.OrdinalIgnoreCase);
        if (gitIndex >= 0)
        {
            return path[..gitIndex];
        }

        return normalized.EndsWith("/.git", StringComparison.OrdinalIgnoreCase)
            ? path[..^5]
            : path;
    }

    private async Task SaveSnapshotAsync()
    {
        try
        {
            await _snapshotStore.SaveAsync(_store.Items.ToList(), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to save repository snapshot");
        }
    }

    /// <summary>
    /// Creates a pipeline that only re-reads actively monitored repositories
    /// from the store rather than scanning the entire file system.
    /// </summary>
    private IObservable<RepositoryInfo> CreateMonitoredRefreshPipeline(CancellationToken ct = default)
    {
        var monitored = _store.Items
            .Where(r => _monitoringState.IsMonitored(r.SafePath))
            .ToList();

        if (monitored.Count == 0)
        {
            return Observable.Empty<RepositoryInfo>();
        }

        _logger.LogInformation("Starting periodic refresh of {RepositoryCount} monitored repositories", monitored.Count);

        return monitored
            .ToObservable()
            .SelectMany(repo => Observable.FromAsync(async token =>
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, token);
                RepositoryInfo? updated = await ReadSharedRefreshAsync(repo.Path, true, linkedCts.Token).ConfigureAwait(false);
                linkedCts.Token.ThrowIfCancellationRequested();
                if (updated != null)
                {
                    PreserveWorktreeMetadata(updated);
                    updated.LastSeen = DateTimeOffset.UtcNow;
                    updated.LastUpdated = DateTimeOffset.UtcNow;
                }
                return updated;
            }))
            .Where(repo => repo != null)
            .Select(repo => repo!)
            .Buffer(TimeSpan.FromMilliseconds(500))
            .Where(batch => batch.Count > 0)
            .Do(batch => _store.AddOrUpdateRange(batch))
            .SelectMany(batch => batch);
    }

    private void OnRepositoryChangeDetected(RepositoryChangeEvent changeEvent)
    {
        if (_configuration.EnableWorktrees
            && changeEvent.Path.Replace('\\', '/').Contains("/.git/worktrees/", StringComparison.OrdinalIgnoreCase))
        {
            _familyRescans.OnNext(Unit.Default);
            return;
        }

        var changedPath = NormalizeToSafePath(changeEvent.Path);
        if (_configuration.EnableWorktrees)
        {
            if (changeEvent.ChangeType == RepositoryChangeType.Removed)
            {
                _store.Remove(changedPath);
                _familyRescans.OnNext(Unit.Default);
                return;
            }

            if (!_store.Lookup(changedPath).HasValue)
            {
                _familyRescans.OnNext(Unit.Default);
                return;
            }

            _familyRescans.OnNext(Unit.Default);
        }
        else if (!_store.Lookup(changedPath).HasValue
                 && _fileSystem.File.Exists(_fileSystem.Path.Combine(GetRepositoryRoot(changeEvent.Path), ".git")))
        {
            return;
        }

        switch (changeEvent.ChangeType)
        {
            case RepositoryChangeType.Added:
            case RepositoryChangeType.Modified:
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("Repository change detected: {ChangeType} at {Path}", changeEvent.ChangeType, changeEvent.Path);
                }
                _ = ReadAndUpdateRepositoryAsync(changeEvent.Path);
                break;

            case RepositoryChangeType.Removed:
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("Repository removal detected at {Path}", changeEvent.Path);
                }
                var safePath = NormalizeToSafePath(changeEvent.Path);
                _store.Remove(safePath);
                break;
        }
    }

    private async Task ReadAndUpdateRepositoryAsync(string path)
    {
        const int MAX_RETRIES = 3;

        for (var attempt = 0; attempt < MAX_RETRIES; attempt++)
        {
            try
            {
                RepositoryInfo? repo = await _reader.ReadAsync(path, CancellationToken.None).ConfigureAwait(false);
                if (repo == null)
                {
                    return;
                }

                PreserveWorktreeMetadata(repo);
                repo.LastSeen = DateTimeOffset.UtcNow;
                repo.LastUpdated = repo.LastSeen;
                _store.AddOrUpdate(repo);

                return;
            }
            catch (Exception ex) when (attempt < MAX_RETRIES - 1)
            {
                _logger.LogDebug(ex, "Attempt {Attempt} failed to read repository at {Path}, retrying", attempt + 1, path);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to read repository after change at {Path}", path);
            }
        }
    }

    private int _stalenessCheckRunning;

    public bool IsStalenessCheckRunning => Volatile.Read(ref _stalenessCheckRunning) != 0;

    public void RemoveStaleRepositories()
    {
        if (Interlocked.CompareExchange(ref _stalenessCheckRunning, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var staleKeys = _store.Items
                .Where(repo => !_fileSystem.Directory.Exists(repo.Path))
                .Select(repo => repo.SafePath)
                .ToList();

            foreach (var key in staleKeys)
            {
                _logger.LogInformation("Removing stale repository: {SafePath}", key);
                _store.Remove(key);
            }
        }
        finally
        {
            Interlocked.Exchange(ref _stalenessCheckRunning, 0);
        }
    }

    private int _refreshRunning;

    public async Task RefreshAllAsync(CancellationToken ct = default)
    {
        if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0)
        {
            _logger.LogDebug("RefreshAll skipped, already in progress");
            return;
        }

        try
        {
            RepositoryInfo[] repos = _store.Items
                .Where(r => _monitoringState.IsMonitored(r.SafePath))
                .ToArray();
            if (repos.Length == 0)
            {
                return;
            }

            _logger.LogInformation("Starting refresh of {RepositoryCount} monitored repositories", repos.Length);

            // Collect all results first, then apply as a single batch to avoid
            // flooding the UI thread with individual DynamicData change notifications.
            var bag = new System.Collections.Concurrent.ConcurrentBag<RepositoryInfo>();

            await Parallel.ForEachAsync(
                repos,
                ct,
                async (repo, token) =>
                {
                    try
                    {
                        RepositoryInfo? updated = await ReadSharedRefreshAsync(repo.Path, true, token).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (updated == null)
                        {
                            return;
                        }

                        PreserveWorktreeMetadata(updated);
                        updated.LastSeen = DateTimeOffset.UtcNow;
                        updated.LastUpdated = DateTimeOffset.UtcNow;
                        bag.Add(updated);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "Failed to refresh repository {Path}", repo.Path);
                    }
                }).ConfigureAwait(false);

            ct.ThrowIfCancellationRequested();
            if (!bag.IsEmpty)
            {
                _store.AddOrUpdateRange(bag);
            }

            _logger.LogInformation("Refreshed {UpdatedCount} of {RepositoryCount} monitored repositories", bag.Count, repos.Length);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshRunning, 0);
        }
    }

    private static readonly TimeSpan _refreshThreshold = TimeSpan.FromSeconds(2);

    public async Task<RepositoryInfo?> RefreshRepositoryAsync(string repositoryPath, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(repositoryPath);
        ct.ThrowIfCancellationRequested();

        try
        {
            // If the store already has a recent snapshot, skip the expensive
            // LibGit2Sharp read entirely.  The file-system watcher keeps the
            // store up-to-date in near real-time, so a short freshness window
            // is safe and avoids RetrieveStatus() on every context-menu open.
            var safePath = NormalizeToSafePath(repositoryPath);
            var existing = _store.Lookup(safePath);
            if (existing.HasValue && (DateTimeOffset.UtcNow - existing.Value.LastUpdated) < _refreshThreshold
                && !HasPendingRefresh(safePath))
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("Repository refresh cache hit for {Path}", repositoryPath);
                }
                return existing.Value;
            }

            RepositoryInfo? updated = await ReadSharedRefreshAsync(repositoryPath, false, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (updated == null)
            {
                return null;
            }

            PreserveWorktreeMetadata(updated);
            updated.LastSeen = DateTimeOffset.UtcNow;
            updated.LastUpdated = updated.LastSeen;
            _store.AddOrUpdate(updated);
            return updated;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.LogDebug(ex, "Failed to refresh repository {Path}", repositoryPath);
            }
            return null;
        }
    }

    private bool HasPendingRefresh(string safePath)
    {
        lock (_refreshLock)
        {
            return _pendingRefreshes.ContainsKey(safePath);
        }
    }

    private async Task<RepositoryInfo?> ReadSharedRefreshAsync(string path, bool readHeadFirst, CancellationToken ct)
    {
        var safePath = NormalizeToSafePath(path);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            PendingRefresh pending;
            bool draining;
            lock (_refreshLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (!_pendingRefreshes.TryGetValue(safePath, out pending!))
                {
                    pending = new PendingRefresh();
                    _pendingRefreshes.Add(safePath, pending);

                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug("Repository refresh {RefreshId} started for {Path}", pending.Id, safePath);
                        
                    }
                    _ = Task.Run(() => RunSharedRefreshAsync(path, safePath, readHeadFirst, pending), CancellationToken.None);
                }
                else
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug("Repository refresh {RefreshId} joined for {Path}", pending.Id, safePath);
                    }
                }

                draining = pending.Cancellation.IsCancellationRequested;
                if (!draining)
                {
                    pending.Waiters++;
                }
            }

            if (draining)
            {
                // A native read cannot be interrupted. Let it exit before starting another
                // read for this repository, even if a new hover arrives meanwhile.
                try
                {
                    await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.LogDebug("Repository refresh {RefreshId} drained after cancellation", pending.Id);
                    }
                }

                continue;
            }

            try
            {
                return await pending.Completion.Task.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                lock (_refreshLock)
                {
                    pending.Waiters--;
                    if (pending.Waiters == 0 && !pending.Completion.Task.IsCompleted)
                    {
                        if (_logger.IsEnabled(LogLevel.Debug))
                        {
                            _logger.LogDebug("Repository refresh {RefreshId} cancelled: no remaining callers", pending.Id);
                            
                        }
                        pending.Cancellation.Cancel();
                    }
                }
            }
        }
    }

    private async Task RunSharedRefreshAsync(string path, string safePath, bool readHeadFirst, PendingRefresh pending)
    {
        RepositoryInfo? result = null;
        var ct = pending.Cancellation.Token;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (readHeadFirst)
            {
                var headPath = _fileSystem.Path.Combine(path, ".git", "HEAD");
                result = await _reader.ReadAsync(headPath, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
            }

            result ??= await _reader.ReadAsync(path, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _logger.LogDebug("Repository refresh {RefreshId} cancelled for {Path}", pending.Id, safePath);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Repository refresh {RefreshId} failed for {Path}", pending.Id, safePath);
        }
        finally
        {
            lock (_refreshLock)
            {
                _pendingRefreshes.Remove(safePath);
                if (ct.IsCancellationRequested)
                {
                    pending.Completion.TrySetCanceled(ct);
                }
                else
                {
                    pending.Completion.TrySetResult(result);
                }

                pending.Cancellation.Dispose();
            }
        }
    }

    private sealed class PendingRefresh
    {
        public Guid Id { get; } = Guid.NewGuid();

        public CancellationTokenSource Cancellation { get; } = new();

        public TaskCompletionSource<RepositoryInfo?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Waiters { get; set; }
    }

    private static string NormalizeToSafePath(string path)
    {
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        // Only the .git path component denotes metadata; names such as .github do not.
        var gitIndex = normalized.IndexOf("/.git/", StringComparison.OrdinalIgnoreCase);
        if (gitIndex >= 0)
        {
            return normalized[..gitIndex];
        }

        return normalized.EndsWith("/.git", StringComparison.OrdinalIgnoreCase)
            ? normalized[..^5]
            : normalized;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        lock (_refreshLock)
        {
            _disposed = true;
            foreach (PendingRefresh pending in _pendingRefreshes.Values)
            {
                pending.Cancellation.Cancel();
            }
        }
        _subscriptions?.Dispose();
    }
}