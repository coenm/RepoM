namespace RepoM.Core.Repositories.Tests.Watching;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.IO.Abstractions.TestingHelpers;
using System.Linq;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using FakeItEasy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Reactive.Testing;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Watching;
using Xunit;

public class FileSystemRepositoryWatcherTests : IDisposable
{
    private readonly MockFileSystem _mockFileSystem;
    private readonly FileSystemRepositoryWatcher _sut;

    public FileSystemRepositoryWatcherTests()
    {
        _mockFileSystem = new MockFileSystem();
        _sut = new FileSystemRepositoryWatcher(_mockFileSystem, NullLogger.Instance);
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenFileSystemIsNull()
    {
        var act = () => new FileSystemRepositoryWatcher(null!, NullLogger.Instance);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Constructor_ShouldThrow_WhenLoggerIsNull()
    {
        var act = () => new FileSystemRepositoryWatcher(_mockFileSystem, null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Watch_ShouldThrow_WhenPathsIsNull()
    {
        var act = () => _sut.Watch(null!);
        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public void Watch_ShouldReturnObservable_WhenPathsAreEmpty()
    {
        // Act
        var observable = _sut.Watch([]);

        // Assert
        observable.Should().NotBeNull();
    }

    [Fact]
    public async Task Watch_ShouldNotEmitEvents_WhenPathDoesNotExist()
    {
        // Act - Watch is long-running (never completes), so use Take with timeout
        var hasEvents = false;
        using var subscription = _sut.Watch(["/nonexistent",])
            .Take(TimeSpan.FromMilliseconds(200))
            .Subscribe(_ => hasEvents = true);

        await Task.Delay(300);

        // Assert
        hasEvents.Should().BeFalse();
    }

    [Fact]
    public void Dispose_ShouldBeIdempotent()
    {
        var act = () =>
        {
            _sut.Dispose();
            _sut.Dispose();
        };
        act.Should().NotThrow();
    }

    [Fact]
    public void Watch_ShouldEmitAddedEvent_WhenHeadFileIsCreated()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateCreated(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Should().ContainSingle();
        run.Events[0].ChangeType.Should().Be(RepositoryChangeType.Added);
        run.Events[0].Path.Should().Be(@"c:\repos\myrepo\.git\logs\HEAD");
    }

    [Fact]
    public void Watch_ShouldEmitModifiedEvent_WhenHeadFileIsChanged()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Should().ContainSingle().Which.ChangeType.Should().Be(RepositoryChangeType.Modified);
    }

    [Fact]
    public void Watch_ShouldEmitRemovedEvent_WhenHeadFileIsDeleted()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateDeleted(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Should().ContainSingle().Which.ChangeType.Should().Be(RepositoryChangeType.Removed);
    }

    [Fact]
    public void Watch_ShouldEmitModifiedEvent_WhenHeadFileIsRenamed()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateRenamed(@"c:\repos\myrepo\.git\logs", "HEAD", "HEAD.old");
        run.AdvancePastDebounce();

        run.Events.Should().ContainSingle().Which.ChangeType.Should().Be(RepositoryChangeType.Modified);
    }

    [Fact]
    public void Watch_ShouldIgnoreNonGitPaths()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateChanged(@"c:\repos\myrepo\src", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Should().BeEmpty();
    }

    [Fact]
    public void Watch_ShouldIgnoreNonHeadFiles()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git", "config");
        run.AdvancePastDebounce();

        run.Events.Should().BeEmpty();
    }

    [Fact]
    public void Watch_ShouldDebounceRapidChangesForSameRepository()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.Scheduler.AdvanceBy(run.Debounce.Ticks / 2);
        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.Scheduler.AdvanceBy(run.Debounce.Ticks / 2);
        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.Events.Should().BeEmpty("changes within the debounce interval postpone the event");

        run.AdvancePastDebounce();
        run.AdvancePastDebounce();

        run.Events.Should().ContainSingle();
    }

    [Fact]
    public void Watch_ShouldEmitSeparateEventsForDifferentRepositories()
    {
        using var run = WatchRun.Start();

        run.Watcher.SimulateChanged(@"c:\repos\repo1\.git\logs", "HEAD");
        run.Watcher.SimulateChanged(@"c:\repos\repo2\.git\logs", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Select(e => e.Path).Should().BeEquivalentTo(
            @"c:\repos\repo1\.git\logs\HEAD",
            @"c:\repos\repo2\.git\logs\HEAD");
    }

    [Fact]
    public void Watch_ShouldConfigureWatcherCorrectly()
    {
        // Arrange
        var dummyWatcher = new DummyFileSystemWatcher();
        var fileSystemWatcher = A.Fake<IFileSystemWatcher>(o => o.Wrapping(dummyWatcher));
        var fileSystem = A.Fake<IFileSystem>();
        A.CallTo(() => fileSystem.FileSystemWatcher.New(@"c:\repos")).Returns(fileSystemWatcher);
        A.CallTo(() => fileSystem.Directory.Exists(@"c:\repos")).Returns(true);
        var sut = new FileSystemRepositoryWatcher(fileSystem, NullLogger.Instance);

        // Act
        using var subscription = sut.Watch([@"c:\repos",]).Subscribe(_ => { });

        // Assert
        A.CallToSet(() => fileSystemWatcher.Filter).To("HEAD").MustHaveHappened();
        A.CallToSet(() => fileSystemWatcher.IncludeSubdirectories).To(true).MustHaveHappened();
        A.CallToSet(() => fileSystemWatcher.EnableRaisingEvents).To(true).MustHaveHappened();
    }

    [Fact]
    public void Watch_ShouldHandleWatcherCreationFailure()
    {
        // Arrange
        var fileSystem = A.Fake<IFileSystem>();
        A.CallTo(() => fileSystem.Directory.Exists(@"c:\repos")).Returns(true);
        A.CallTo(() => fileSystem.FileSystemWatcher.New(@"c:\repos")).Throws(new IOException("access denied"));
        var scheduler = new TestScheduler();
        var sut = new FileSystemRepositoryWatcher(fileSystem, NullLogger.Instance, scheduler);
        var events = new List<RepositoryChangeEvent>();

        // Act - should not throw, just log the error
        using var subscription = sut.Watch([@"c:\repos",]).Subscribe(events.Add);
        scheduler.AdvanceBy(sut.DebounceInterval.Ticks * 2);

        // Assert
        events.Should().BeEmpty();
    }

    [Fact]
    public void Watch_ShouldStopRaisingEvents_WhenSubscriptionDisposed()
    {
        var run = WatchRun.Start();

        run.Dispose();
        run.Watcher.SimulateChanged(@"c:\repos\myrepo\.git\logs", "HEAD");
        run.AdvancePastDebounce();

        run.Events.Should().BeEmpty();
    }

    /// <summary>Watches <c>c:\repos</c> through a dummy watcher; the debounce runs on virtual time, so tests do not depend on timers or thread-pool load.</summary>
    private sealed class WatchRun : IDisposable
    {
        private readonly IDisposable _subscription;

        private WatchRun(FileSystemRepositoryWatcher sut, DummyFileSystemWatcher watcher, TestScheduler scheduler)
        {
            Watcher = watcher;
            Scheduler = scheduler;
            Debounce = sut.DebounceInterval;
            _subscription = sut.Watch([@"c:\repos",]).Subscribe(Events.Add);
        }

        public DummyFileSystemWatcher Watcher { get; }

        public TestScheduler Scheduler { get; }

        public TimeSpan Debounce { get; }

        public List<RepositoryChangeEvent> Events { get; } = [];

        public static WatchRun Start()
        {
            var dummyWatcher = new DummyFileSystemWatcher();
            var fileSystemWatcher = A.Fake<IFileSystemWatcher>(o => o.Wrapping(dummyWatcher));
            var fileSystem = A.Fake<IFileSystem>();
            A.CallTo(() => fileSystem.FileSystemWatcher.New(A<string>._)).Returns(fileSystemWatcher);
            A.CallTo(() => fileSystem.Directory.Exists(@"c:\repos")).Returns(true);
            var scheduler = new TestScheduler();
            return new WatchRun(new FileSystemRepositoryWatcher(fileSystem, NullLogger.Instance, scheduler), dummyWatcher, scheduler);
        }

        public void AdvancePastDebounce() => Scheduler.AdvanceBy(Debounce.Ticks + 1);

        public void Dispose() => _subscription.Dispose();
    }
    public void Dispose()
    {
        _sut.Dispose();
    }
}
