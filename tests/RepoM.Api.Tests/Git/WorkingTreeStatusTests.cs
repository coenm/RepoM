namespace RepoM.Api.Tests.Git;

using System;
using System.Threading;
using AwesomeAssertions;
using RepoM.Api.Git;
using Xunit;
using GitCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

public sealed class WorkingTreeStatusTests
{
    private const string VALID_HEADERS =
        "# branch.oid 0123456789012345678901234567890123456789\0# branch.head main\0";

    [Fact]
    public void Parse_ShouldCollectStatusCountsAndTrackingHeaders()
    {
        var output = "# unknown header\0"
            + "# branch.oid 0123456789012345678901234567890123456789\0"
            + "# branch.head main\0# branch.upstream origin/main\0# branch.ab +0 -5\0"
            + "? untracked.txt\0"
            + "1 A. N... 000000 100644 100644 a b added.txt\0"
            + "1 M. N... 100644 100644 100644 a b staged.txt\0"
            + "1 D. N... 100644 000000 000000 a b removed.txt\0"
            + "1 .M N... 100644 100644 100644 a b modified.txt\0"
            + "1 .D N... 100644 100644 000000 a b missing.txt\0"
            + "u UU N... 100644 100644 100644 100644 a b c conflict.txt\0";

        var status = Parse(output);

        status.Untracked.Should().Be(1);
        status.Added.Should().Be(1);
        status.Staged.Should().Be(1);
        status.Removed.Should().Be(1);
        status.Modified.Should().Be(1);
        status.Missing.Should().Be(1);
        status.BranchName.Should().Be("main");
        status.CommitId.Should().Be("0123456789012345678901234567890123456789");
        status.Upstream.Should().Be("origin/main");
        status.AheadBy.Should().Be(0);
        status.BehindBy.Should().Be(5);
    }

    [Theory]
    [InlineData("# branch.head main\0# branch.oid (initial)\0")]
    [InlineData("# branch.head (detached)\0# branch.oid 0123456789012345678901234567890123456789\0")]
    [InlineData("# branch.head main\0# branch.oid 0123456789012345678901234567890123456789012345678901234567890123\0")]
    public void Parse_ShouldAcceptValidInitialDetachedAndLongObjectIds(string headers)
    {
        var status = Parse(headers);

        status.BranchName.Should().NotBeEmpty();
        status.CommitId.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad")]
    [InlineData("? no-terminator")]
    [InlineData("#x\0")]
    [InlineData("# branch.head main\0# branch.head other\0" + VALID_HEADERS)]
    [InlineData("# branch.oid (initial)\0# branch.oid (initial)\0# branch.head main\0")]
    [InlineData(VALID_HEADERS + "# branch.upstream origin/main\0# branch.upstream origin/other\0")]
    [InlineData(VALID_HEADERS + "# branch.upstream \0")]
    [InlineData(VALID_HEADERS + "# branch.ab +1 -2\0# branch.ab +3 -4\0")]
    [InlineData(VALID_HEADERS + "# branch.ab +x -2\0")]
    [InlineData(VALID_HEADERS + "# branch.ab +1 -x\0")]
    [InlineData(VALID_HEADERS + "# branch.ab 1 -2\0")]
    [InlineData(VALID_HEADERS + "# branch.ab +1 2\0")]
    [InlineData("# branch.head main\0")]
    [InlineData("# branch.oid 0123456789012345678901234567890123456789\0")]
    [InlineData("# branch.head main\0# branch.oid invalid\0")]
    [InlineData("# branch.head main\0# branch.oid 012345678901234567890123456789012345678g\0")]
    [InlineData("# branch.head (detached)\0# branch.oid (initial)\0")]
    [InlineData("# branch.head (detached)\0# branch.oid 0123456789012345678901234567890123456789\0# branch.upstream origin/main\0")]
    [InlineData("# branch.head main\0# branch.oid (initial)\0# branch.upstream origin/main\0# branch.ab +1 -0\0")]
    [InlineData(VALID_HEADERS + "# branch.ab +1 -0\0")]
    [InlineData(VALID_HEADERS + "2 R. N... 100644 100644 100644 a b R100 new.txt\0old.txt\0")]
    [InlineData(VALID_HEADERS + "1 M. N... 100644 100644 100644 a b \0")]
    [InlineData(VALID_HEADERS + "1 M N... 100644 100644 100644 a b file.txt\0")]
    [InlineData(VALID_HEADERS + "1 .. N... 100644 100644 100644 a b file.txt\0")]
    [InlineData(VALID_HEADERS + "1 XM N... 100644 100644 100644 a b file.txt\0")]
    [InlineData(VALID_HEADERS + "1 .X N... 100644 100644 100644 a b file.txt\0")]
    [InlineData(VALID_HEADERS + "u UU N... 100644 100644 a b c conflict.txt\0")]
    [InlineData(VALID_HEADERS + "u UU N... 100644 100644 100644 100644 a b c \0")]
    [InlineData(VALID_HEADERS + "u XX N... 100644 100644 100644 100644 a b c file.txt\0")]
    public void Parse_ShouldRejectMalformedStatus(string output)
    {
        Action parse = () => Parse(output);

        parse.Should().Throw<GitCommandException>();
    }

    [Fact]
    public void Parse_ShouldThrowWhenCancellationIsRequestedBetweenRecords()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Action parse = () => WorkingTreeStatus.Parse(VALID_HEADERS + "? file.txt\0", cts.Token);

        parse.Should().Throw<OperationCanceledException>();
    }

    private static WorkingTreeStatus Parse(string output)
    {
        return WorkingTreeStatus.Parse(output, CancellationToken.None);
    }
}
