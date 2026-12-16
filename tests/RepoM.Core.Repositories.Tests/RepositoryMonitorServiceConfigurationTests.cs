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
        var interval = TimeSpan.FromTicks(ticks);

        var configuration = new RepositoryMonitorServiceConfiguration(interval);

        configuration.SnapshotSaveDebounceInterval.Should().Be(interval);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Constructor_ShouldRejectNegativeInterval(long ticks)
    {
        Action create = () => new RepositoryMonitorServiceConfiguration(TimeSpan.FromTicks(ticks));

        create.Should().Throw<ArgumentOutOfRangeException>()
            .WithParameterName("snapshotSaveDebounceInterval");
    }
}
