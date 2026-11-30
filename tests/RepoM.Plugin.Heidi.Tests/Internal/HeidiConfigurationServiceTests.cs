namespace RepoM.Plugin.Heidi.Tests.Internal;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading.Tasks;
using FakeItEasy;
using AwesomeAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Reactive.Testing;
using RepoM.Core.Plugin.Repository;
using RepoM.Plugin.Heidi.Interface;
using RepoM.Plugin.Heidi.Internal;
using RepoM.Plugin.Heidi.Internal.Config;
using VerifyTests;
using VerifyXunit;
using Xunit;

public class HeidiConfigurationServiceTests : IDisposable
{
    private const string FILENAME = "heidi.portable.txt";
    private const string PATH = @"C:\heidi\";
    private readonly string _fullFilename = Path.Combine(PATH, FILENAME);
    private readonly TimeSpan _initTimeout = TimeSpan.FromSeconds(30);
    private readonly TestScheduler _scheduler = new();

    private readonly IFileSystem _fileSystem;
    private readonly IHeidiPortableConfigReader _configReader;
    private readonly IHeidiSettings _heidiSettings;
    private readonly IFileSystemWatcher _fileWatcher;
    private readonly IRepository _repository;
    private readonly IHeidiRepositoryExtractor _heidiRepositoryExtractor;
    private readonly HeidiConfigurationService _sut;
    private readonly ChangeEventDummyFileSystemWatcher _changeEventDummyFileSystemWatcher;
    private readonly List<HeidiSingleDatabaseConfiguration> _heidiConfigurationResult;
    private readonly VerifySettings _verifySettings;
    private readonly List<RepoHeidi> _heidis;

    public HeidiConfigurationServiceTests()
    {
        _verifySettings = new VerifySettings();
        _verifySettings.UseDirectory("Verified");

        _changeEventDummyFileSystemWatcher = new ChangeEventDummyFileSystemWatcher();
        _fileWatcher = A.Fake<IFileSystemWatcher>(o => o.Wrapping(_changeEventDummyFileSystemWatcher));

        _fileSystem = A.Fake<IFileSystem>();
        _configReader = A.Fake<IHeidiPortableConfigReader>();
        _heidiSettings = A.Fake<IHeidiSettings>();
        _repository = A.Fake<IRepository>();
        _heidiRepositoryExtractor = A.Fake<IHeidiRepositoryExtractor>();
        _sut = new HeidiConfigurationService(NullLogger.Instance, _fileSystem, _configReader, _heidiRepositoryExtractor, _heidiSettings, _scheduler);

        A.CallTo(() => _fileSystem.FileSystemWatcher.New(A<string>._, A<string>._)).Returns(_fileWatcher);
        A.CallTo(() => _heidiSettings.ConfigFilename).Returns(FILENAME);
        A.CallTo(() => _heidiSettings.ConfigPath).Returns(PATH);
        A.CallTo(() => _fileSystem.File.Exists(_fullFilename)).Returns(true);

        A.CallTo(() => _repository.Remotes)
         .Returns([
                 new("bb", "http://github.com/a/b.git"),
                 new("origin", "http://github.com/coenm/RepoM.git"),
             ]);

        _heidis =
            [
                new RepoHeidi("OSS/Github/RepoM-P")
                    {
                        Name = "RepoM Prod",
                        Order = 23,
                        Tags = [],
                        Repository = "RepoM",
                    },

                new RepoHeidi("OSS/Github/RepoM-D")
                    {
                        Name = "RepoM Dev!!",
                        Order = 5,
                        Tags = [],
                        Repository = "RepoM",
                    },

                new RepoHeidi("OSS/Abc")
                    {
                        Name = "Abc Prod",
                        Order = 0,
                        Tags = [],
                        Repository = "Abc",
                    },

            ];

        _heidiConfigurationResult =
            [
                new HeidiSingleDatabaseConfiguration("OSS/Github/RepoM-P")
                    {
                        // Order = 23,
                        // Environment = "Production",
                        // Name = "RepoM Prod",
                        // Repositories = new []{ "RepoM", },
                    },

                new HeidiSingleDatabaseConfiguration("OSS/Github/RepoM-D")
                    {
                        // Order = 5,
                        // Environment = "Development",
                        // Name = "RepoM Dev!!",
                        // Repositories = new []{ "RepoM", "RepomTest", },
                    },

                new HeidiSingleDatabaseConfiguration("OSS/Abc")
                    {
                        // Order = 0,
                        // Environment = "Production",
                        // Name = "Abc Prod",
                        // Repositories = new []{ "Abc", },
                    },

            ];
    }

    public static IEnumerable<object[]> CtorNullArguments
    {
        get
        {
            var l = A.Dummy<ILogger>();
            var fs = A.Dummy<IFileSystem>();
            var hpcr = A.Dummy<IHeidiPortableConfigReader>();
            var hre = A.Dummy<IHeidiRepositoryExtractor>();
            var hs = A.Dummy<IHeidiSettings>();

            yield return [l, fs, hpcr, hre, null!,];
            yield return [l, fs, hpcr, null!, hs,];
            yield return [l, fs, null!, hre, hs,];
            yield return [l, null!, hpcr, hre, hs,];
            yield return [null!, fs, hpcr, hre, hs,];
        }
    }

    [Theory]
    [MemberData(nameof(CtorNullArguments))]
    internal void Ctor_ShouldThrow_WhenArgumentIsNull(
        ILogger? logger,
        IFileSystem? fileSystem,
        IHeidiPortableConfigReader? reader,
        IHeidiRepositoryExtractor? heidiRepositoryExtractor,
        IHeidiSettings? heidiSettings)
    {
        // arrange

        // act
        Action act = () => _ = new HeidiConfigurationService(logger!, fileSystem!, reader!, heidiRepositoryExtractor!, heidiSettings!);

        // assert
        act.Should().ThrowExactly<ArgumentNullException>();
    }

    [Fact]
    public async Task GetAllDatabases_ShouldReturnDatabases_WhenInitializedCompleted()
    {
        // arrange
        A.CallTo(() => _configReader.ParseAsync(_fullFilename))
         .Returns(Task.FromResult(_heidiConfigurationResult));
        await InitializeAndWaitAsync();

        // act
        ImmutableArray<HeidiSingleDatabaseConfiguration> result = _sut.GetAllDatabases();
        
        // assert
        result.Should().BeEquivalentTo(_heidiConfigurationResult);
    }
    
    [Fact]
    public async Task GetByRepository_ShouldReturnDatabasesForSpecificRepository_WhenInitializationIsFinished()
    {
        // arrange
        A.CallTo(() => _fileSystem.File.Exists(_fullFilename)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(_fullFilename))
         .Returns(Task.FromResult(_heidiConfigurationResult));

        RepoHeidi? aRef;
        A.CallTo(() => _heidiRepositoryExtractor.TryExtract(A<HeidiSingleDatabaseConfiguration>._, out aRef))
         .ReturnsLazily(call =>
             {
                 if (call.Arguments.First() is HeidiSingleDatabaseConfiguration h)
                 {
                     return _heidis.Any(x => x.HeidiKey.Equals(h.Key));
                 }

                 throw new Exception("thrown by test");
             })
         .AssignsOutAndRefParametersLazily((HeidiSingleDatabaseConfiguration config, RepoHeidi? output) =>
             {
                 RepoHeidi[] matches = _heidis.Where(x => x.HeidiKey.Equals(config.Key)).ToArray();
                 if (matches.Length > 0)
                 {
                     return [matches.First(),];
                 }
                 return [null!,];

             });

        await InitializeAndWaitAsync();

        // act
        IEnumerable<RepositoryHeidiConfiguration> result = _sut.GetByRepository(_repository);
        
        // assert
        _ = await Verifier.Verify(result, _verifySettings);
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("cc")]
    public async Task GetByRepository_ShouldReturnEmpty_WhenInitializationIsFinishedButNothingFoundForRepository(string originKey)
    {
        // arrange
        A.CallTo(() => _repository.Remotes)
         .Returns(
             [
                 new("bb", "http://github.com/a/b.git"),
                 new(originKey, "http://github.com/coenm/Abcd.git"),
             ]);

        A.CallTo(() => _fileSystem.File.Exists(_fullFilename)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(_fullFilename))
         .Returns(Task.FromResult(_heidiConfigurationResult));

        await InitializeAndWaitAsync();

        // act
        IEnumerable<RepositoryHeidiConfiguration> result = _sut.GetByRepository(_repository);
        
        // assert
        result.Should().BeEmpty();
    }


    [Theory]
    [InlineData(" ")]
    [InlineData("")]
    [InlineData(null)]
    public async Task GetByKey_ShouldReturnEmpty_WhenKeyIsNullOrEmpty(string? key)
    {
        // arrange
        A.CallTo(() => _fileSystem.File.Exists(_fullFilename)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(_fullFilename))
         .Returns(Task.FromResult(_heidiConfigurationResult));

        await InitializeAndWaitAsync();

        // act
        IEnumerable<RepositoryHeidiConfiguration> result = _sut.GetByKey(key!);

        // assert
        result.Should().BeEmpty();
    }

    [Fact]
    public async Task InitializeAsync_ShouldReadHeidiFile_WhenFileExists()
    {
        A.CallTo(() => _fileSystem.File.Exists(_fullFilename)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(_fullFilename))
         .Returns(Task.FromResult(_heidiConfigurationResult));

        // act
        await InitializeAndWaitAsync();

        // assert
        A.CallTo(() => _fileSystem.FileSystemWatcher.New(A<string>._, A<string>._)).MustHaveHappened();
        A.CallTo(() => _configReader.ParseAsync(_fullFilename)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task InitializeAsync_ShouldNotReadHeidiFile_WhenFileNotExists()
    {
        // arrange
        A.CallTo(() => _fileSystem.File.Exists(A<string>._)).Returns(false);

        // act
        await _sut.InitializeAsync();

        // assert
        A.CallTo(() => _fileSystem.FileSystemWatcher.New(A<string>._, A<string>._)).MustNotHaveHappened();
        A.CallTo(() => _configReader.ParseAsync(A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task InitializeAsync_ShouldNotSubscribe_WhenFileNotExists()
    {
        A.CallTo(() => _fileSystem.File.Exists(A<string>._)).Returns(false);

        // act
        await _sut.InitializeAsync();

        // assert
        A.CallTo(() => _fileSystem.FileSystemWatcher.New(A<string>._, A<string>._)).MustNotHaveHappened();
    }

    [Fact]
    public async Task Events_ShouldBeBundled_WhenHappeningWithinWindow()
    {
        A.CallTo(() => _fileSystem.File.Exists(A<string>._)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(A<string>._))
         .ReturnsNextFromSequence(
             Task.FromResult(new List<HeidiSingleDatabaseConfiguration>()),
             Task.FromResult(_heidiConfigurationResult));

        await InitializeAndWaitAsync();
        Fake.ClearRecordedCalls(_configReader);

        // act
        _changeEventDummyFileSystemWatcher.Change(PATH, FILENAME);
        _scheduler.AdvanceBy(TimeSpan.FromMilliseconds(100).Ticks);
        _changeEventDummyFileSystemWatcher.Change(PATH, FILENAME);
        _scheduler.AdvanceBy(TimeSpan.FromMilliseconds(100).Ticks);
        _changeEventDummyFileSystemWatcher.Change(PATH, FILENAME);

        _scheduler.AdvanceBy(_sut.FileEventsThrottleTimeout.Ticks - 1);
        A.CallTo(() => _configReader.ParseAsync(_fullFilename)).MustNotHaveHappened();
        _scheduler.AdvanceBy(2);

        // assert
        A.CallTo(() => _configReader.ParseAsync(_fullFilename)).MustHaveHappenedOnceExactly();
    }

    [Fact]
    public async Task Dispose_ShouldRemoveSubscription()
    {
        A.CallTo(() => _fileSystem.File.Exists(A<string>._)).Returns(true);
        A.CallTo(() => _configReader.ParseAsync(A<string>._))
         .Returns(Task.FromResult(new List<HeidiSingleDatabaseConfiguration>()));

        await InitializeAndWaitAsync();
        
        Fake.ClearRecordedCalls(_configReader);

        // act
        _changeEventDummyFileSystemWatcher.Change(PATH, FILENAME);
        _scheduler.AdvanceBy(TimeSpan.FromMilliseconds(100).Ticks);
        _sut.Dispose();

        _changeEventDummyFileSystemWatcher.Change(PATH, FILENAME);
        _scheduler.AdvanceBy(_sut.FileEventsThrottleTimeout.Ticks + 1);

        // assert
        A.CallTo(() => _configReader.ParseAsync(_fullFilename)).MustNotHaveHappened();
    }

    [Fact]
    public void Dispose_ShouldDoNothing_WhenNotInitialized()
    {
        // arrange

        // act
        Action act = () => _sut.Dispose();

        // assert
        act.Should().NotThrow();
    }

    public void Dispose() => _sut.Dispose();

    private async Task InitializeAndWaitAsync()
    {
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnUpdated(object? sender, EventArgs args) => updated.TrySetResult();
        _sut.ConfigurationUpdated += OnUpdated;
        try
        {
            await _sut.InitializeAsync();
            await updated.Task.WaitAsync(_initTimeout);
        }
        finally
        {
            _sut.ConfigurationUpdated -= OnUpdated;
        }
    }
}