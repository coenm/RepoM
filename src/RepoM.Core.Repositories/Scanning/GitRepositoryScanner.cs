namespace RepoM.Core.Repositories.Scanning;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO.Abstractions;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using RepoM.Core.Plugin.RepositoryFinder;

public sealed class GitRepositoryScanner : IRepositoryScanner
{
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly IPathSkipper? _pathSkipper;
    private readonly BehaviorSubject<bool> _isScanning = new(false);
    private readonly int _degreeOfParallelism;
    private readonly GitRepositoryScannerSettings _settings;
    private readonly Lock _stateLock = new();
    private int _activeScanCount;
    private bool _disposed;

    public GitRepositoryScanner(IFileSystem fileSystem, ILogger logger, GitRepositoryScannerSettings settings, IPathSkipper? pathSkipper = null)
    {
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        ArgumentNullException.ThrowIfNull(settings);
        _degreeOfParallelism = settings.DegreeOfParallelism;
        _settings = settings;
        _pathSkipper = pathSkipper;
    }

    public IObservable<bool> IsScanning => _isScanning.AsObservable().DistinctUntilChanged();

    public IObservable<string> Scan(IEnumerable<string> paths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(paths);

        return Observable.Create<string>(observer =>
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            // Run the parallel scan on a background thread
            _ = Task.Run(async () =>
            {
                _logger.LogInformation("Scan started ({Workers} workers)", _degreeOfParallelism);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                IncrementScanCount();
                Exception? failure = null;
                try
                {
                    await ScanPathsParallelAsync(paths, observer, cts.Token).ConfigureAwait(false);
                    _logger.LogInformation("Scan completed in {Elapsed}", sw.Elapsed);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogInformation("Scan cancelled after {Elapsed}", sw.Elapsed);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Scan failed after {Elapsed}", sw.Elapsed);
                    failure = ex;
                }

                // Update the scanning state before notifying: subscribers may dispose the scanner as soon as the scan completes.
                DecrementScanCount();
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.LogDebug("IsScanning = {IsScanning} (activeScanCount after decrement)", Volatile.Read(ref _activeScanCount) > 0);
                }

                try
                {
                    if (failure is null)
                    {
                        observer.OnCompleted();
                    }
                    else
                    {
                        observer.OnError(failure);
                    }
                }
                finally
                {
                    cts.Dispose();
                }
            }, CancellationToken.None);

            return Disposable.Create(cts.Cancel); // cts is disposed in the task's finally block
        });
    }

    private async Task ScanPathsParallelAsync(IEnumerable<string> roots, IObserver<string> observer, CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
        });

        // Seed the work queue with all root paths
        var workQueue = new ConcurrentQueue<string>();
        foreach (var root in roots)
        {
            ct.ThrowIfCancellationRequested();

            if (!_fileSystem.Directory.Exists(root))
            {
                _logger.LogWarning("Scan path does not exist: {Path}", root);
                continue;
            }

            _logger.LogInformation("Scanning for repositories in: {Path}", root);
            workQueue.Enqueue(root);
        }

        if (workQueue.IsEmpty)
        {
            return;
        }

        // All workers share a work queue. A worker exits only when the queue is empty
        // AND no other worker is actively processing (i.e. no one can produce new work).
        var workerCount = _degreeOfParallelism;
        var remainingWorkers = workerCount;
        var activeWorkers = 0;
        var completionSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var workers = new Task[workerCount];

        for (var i = 0; i < workerCount; i++)
        {
            workers[i] = Task.Run(() =>
            {
                try
                {
                    var spinWait = new SpinWait();

                    while (!ct.IsCancellationRequested)
                    {
                        if (workQueue.TryDequeue(out var current))
                        {
                            if (ProcessQueuedWorkItem(spinWait, current, workQueue, channel, ref activeWorkers, ct))
                            {
                                return;
                            }
                        }
                        else
                        {
                            // Queue is empty. If no workers are active, no new work can appear.
                            if (Volatile.Read(ref activeWorkers) == 0 && workQueue.IsEmpty)
                            {
                                return;
                            }

                            spinWait.SpinOnce();
                        }
                    }
                }
                finally
                {
                    if (Interlocked.Decrement(ref remainingWorkers) == 0)
                    {
                        completionSignal.TrySetResult();
                    }
                }
            }, CancellationToken.None);
        }

        // Reader task: forward channel items to the observer (serialized)
        var readerTask = Task.Run(async () =>
        {
            try
            {
                await foreach (var path in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    observer.OnNext(path);
                }
            }
            catch (OperationCanceledException)
            {
                // Drain remaining items without forwarding
            }
        }, CancellationToken.None);

        // Wait for all workers to finish or cancellation
        await completionSignal.Task.ConfigureAwait(false);
        
        while (workQueue.TryDequeue(out _))
        {
            // Clear any remaining work items. 
        }

        channel.Writer.Complete();

        // Wait for reader to drain
        await readerTask.ConfigureAwait(false);
        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private bool ProcessQueuedWorkItem(SpinWait spinWait, string current, ConcurrentQueue<string> workQueue, Channel<string> channel, ref int activeWorkers, CancellationToken ct)
    {
        Interlocked.Increment(ref activeWorkers);
        spinWait.Reset();
        try
        {
            ProcessDirectory(current, workQueue, channel.Writer, ct);
        }
        catch (OperationCanceledException)
        {
            return true;
        }
        finally
        {
            Interlocked.Decrement(ref activeWorkers);
        }

        return false;
    }

    private void ProcessDirectory(string current, ConcurrentQueue<string> workQueue, ChannelWriter<string> writer, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (IsGitRepository(current))
        {
            ProcessGitRepository(current, writer);
        }
        else if (_settings.IncludeWorktreeCandidates && IsBareRepositoryCandidate(current))
        {
            writer.TryWrite(current);
        }

        foreach (var dir in GetSubdirectories(current))
        {
            var dirName = _fileSystem.Path.GetFileName(dir);

            if (ShouldSkipDirectory(dirName))
            {
                continue;
            }

            if (_pathSkipper?.ShouldSkip(dir) == true)
            {
                continue;
            }

            workQueue.Enqueue(dir);
        }
    }

    private string[] GetSubdirectories(string current)
    {
        try
        {
            return _fileSystem.Directory.GetDirectories(current);
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (System.IO.DirectoryNotFoundException)
        {
            return [];
        }
    }

    private void ProcessGitRepository(string current, ChannelWriter<string> writer)
    {
        var gitPath = _fileSystem.Path.Combine(current, ".git");
        if (_settings.IncludeWorktreeCandidates && _fileSystem.File.Exists(gitPath))
        {
            writer.TryWrite(current);
            return;
        }

        var headPath = _fileSystem.Path.Combine(gitPath, "logs", "HEAD");
        if (_fileSystem.File.Exists(headPath))
        {
            writer.TryWrite(headPath);
            return;
        }

        var gitHeadPath = _fileSystem.Path.Combine(gitPath, "HEAD");
        if (_fileSystem.File.Exists(gitHeadPath))
        {
            writer.TryWrite(gitHeadPath);
        }
    }

    private bool IsGitRepository(string path)
    {
        var gitDir = _fileSystem.Path.Combine(path, ".git");
        return _fileSystem.Directory.Exists(gitDir) || _fileSystem.File.Exists(gitDir);
    }

    private bool IsBareRepositoryCandidate(string path)
    {
        return _fileSystem.File.Exists(_fileSystem.Path.Combine(path, "HEAD"))
            && _fileSystem.File.Exists(_fileSystem.Path.Combine(path, "config"))
            && _fileSystem.Directory.Exists(_fileSystem.Path.Combine(path, "objects"))
            && _fileSystem.Directory.Exists(_fileSystem.Path.Combine(path, "refs"));
    }

    private static bool ShouldSkipDirectory(string dirName)
    {
        return string.Equals(dirName, ".git", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "node_modules", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "bin", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "obj", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, ".vs", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "$RECYCLE.BIN", StringComparison.OrdinalIgnoreCase)
            || string.Equals(dirName, "System Volume Information", StringComparison.OrdinalIgnoreCase);
    }

    private void IncrementScanCount()
    {
        if (Interlocked.Increment(ref _activeScanCount) == 1)
        {
            PublishScanning(true);
        }
    }

    private void DecrementScanCount()
    {
        if (Interlocked.Decrement(ref _activeScanCount) == 0)
        {
            PublishScanning(false);
        }
    }

    private void PublishScanning(bool scanning)
    {
        lock (_stateLock)
        {
            // A scan may still be finishing on a background thread when the scanner is disposed.
            if (!_disposed)
            {
                _isScanning.OnNext(scanning);
            }
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isScanning.OnCompleted();
            _isScanning.Dispose();
        }
    }
}
