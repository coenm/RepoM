namespace RepoM.Core.Repositories.Tests;

using System;
using AwesomeAssertions;
using Xunit;

public class RepositoryMonitorServiceConfigurationTests
{
    [Theory]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData(long.MaxValue)]
    public void Constructor_ShouldPreserveNonNegativeInterval(long ticks)
    {
        // arrange
        var interval = TimeSpan.FromTicks(ticks);

        // act
        var configuration = new RepositoryMonitorServiceConfiguration(interval);

        // assert
        configuration.SnapshotSaveDebounceInterval.Should().Be(interval);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Constructor_ShouldRejectNegativeInterval(long ticks)
    {
        // arrange
        var interval = TimeSpan.FromTicks(ticks);

        // act
        Action create = () => _ = new RepositoryMonitorServiceConfiguration(interval);

        // assert
        create.Should().Throw<ArgumentOutOfRangeException>().WithParameterName("snapshotSaveDebounceInterval");
    }
}
