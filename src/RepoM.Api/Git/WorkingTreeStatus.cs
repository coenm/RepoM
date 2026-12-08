namespace RepoM.Api.Git;

using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using CliCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

internal readonly record struct WorkingTreeStatus(int Untracked, int Modified, int Missing, int Added, int Staged, int Removed)
{
    public string BranchName { get; init; } = string.Empty;

    public string CommitId { get; init; } = string.Empty;

    public string? Upstream { get; init; }

    public int? AheadBy { get; init; }

    public int? BehindBy { get; init; }

    public static WorkingTreeStatus Parse(string output, CancellationToken ct)
    {
        var counts = new WorkingTreeStatus();
        string? branch = null;
        string? oid = null;
        string? upstream = null;
        int? ahead = null;
        int? behind = null;
        var remaining = output.AsSpan();

        while (!remaining.IsEmpty)
        {
            ct.ThrowIfCancellationRequested();
            var record = ReadRecord(ref remaining);
            if (record[0] == '#')
            {
                // Porcelain v2 permits extra headers; unrecognized names are ignored.
                ParseHeader(record, ref branch, ref oid, ref upstream, ref ahead, ref behind);
                continue;
            }

            if (record[0] == '?')
            {
                counts = counts with { Untracked = counts.Untracked + 1 };
                continue;
            }

            counts = ParseStatusRecord(record, counts);
        }

        ValidateBranchHeaders(branch, oid, upstream, ahead);
        return counts with { BranchName = branch!, CommitId = oid!, Upstream = upstream, AheadBy = ahead, BehindBy = behind };
    }

    private static ReadOnlySpan<char> ReadRecord(ref ReadOnlySpan<char> remaining)
    {
        var end = remaining.IndexOf('\0');
        if (end < 3 || remaining[1] != ' ')
        {
            throw new CliCommandException("Invalid NUL-delimited Git porcelain v2 status output.");
        }

        var record = remaining[..end];
        remaining = remaining[(end + 1)..];
        return record;
    }

    private static void ParseHeader(ReadOnlySpan<char> record, ref string? branch, ref string? oid,
        ref string? upstream, ref int? ahead, ref int? behind)
    {
        if (record.StartsWith("# branch.head "))
        {
            if (branch != null)
            {
                throw new CliCommandException("Duplicate Git branch header.");
            }

            branch = record[14..].ToString();
        }
        else if (record.StartsWith("# branch.oid "))
        {
            if (oid != null)
            {
                throw new CliCommandException("Duplicate Git commit header.");
            }

            oid = record[13..].ToString();
        }
        else if (record.StartsWith("# branch.upstream "))
        {
            ParseUpstreamHeader(record, ref upstream);
        }
        else if (record.StartsWith("# branch.ab "))
        {
            ParseAheadBehindHeader(record, ref ahead, ref behind);
        }
    }

    private static void ParseUpstreamHeader(ReadOnlySpan<char> record, ref string? upstream)
    {
        if (upstream != null)
        {
            throw new CliCommandException("Duplicate Git upstream header.");
        }

        upstream = record[18..].ToString();
        if (upstream.Length == 0)
        {
            throw new CliCommandException("Empty Git upstream header.");
        }
    }

    private static void ParseAheadBehindHeader(ReadOnlySpan<char> record, ref int? ahead, ref int? behind)
    {
        var values = record[12..];
        var separator = values.IndexOf(' ');
        if (ahead != null || separator < 2 || separator + 2 >= values.Length
            || values[0] != '+' || values[separator + 1] != '-'
            || !int.TryParse(values[1..separator], NumberStyles.None, CultureInfo.InvariantCulture, out var aheadValue)
            || !int.TryParse(values[(separator + 2)..], NumberStyles.None, CultureInfo.InvariantCulture, out var behindValue))
        {
            throw new CliCommandException("Invalid Git ahead/behind header.");
        }

        ahead = aheadValue;
        behind = behindValue;
    }

    private static WorkingTreeStatus ParseStatusRecord(ReadOnlySpan<char> record, WorkingTreeStatus counts)
    {
        var fields = record.ToString().Split(' ', record[0] == 'u' ? 11 : 9);
        if (IsUnmergedRecord(record, fields))
        {
            return counts;
        }

        if (record[0] != '1' || fields.Length != 9 || fields[8].Length == 0 || fields[1].Length != 2)
        {
            throw new CliCommandException("Unexpected Git porcelain v2 record (rename detection must be disabled).");
        }

        var code = fields[1];
        if (!IsValidStatusCode(code))
        {
            throw new CliCommandException("Unexpected Git status code.");
        }

        return counts with
        {
            Added = counts.Added + (code[0] == 'A' ? 1 : 0),
            Staged = counts.Staged + (code[0] == 'M' ? 1 : 0),
            Removed = counts.Removed + (code[0] == 'D' ? 1 : 0),
            Modified = counts.Modified + (code[1] == 'M' ? 1 : 0),
            Missing = counts.Missing + (code[1] == 'D' ? 1 : 0),
        };
    }

    private static bool IsUnmergedRecord(ReadOnlySpan<char> record, string[] fields)
    {
        // The six existing counters do not include conflicted entries.
        return record[0] == 'u' && fields.Length == 11 && fields[10].Length > 0
            && fields[1] is "DD" or "AU" or "UD" or "UA" or "DU" or "AA" or "UU";
    }

    private static bool IsValidStatusCode(string code)
    {
        return ".MADT".Contains(code[0]) && ".MDT".Contains(code[1]) && code != "..";
    }

    private static void ValidateBranchHeaders(string? branch, string? oid, string? upstream, int? ahead)
    {
        if (string.IsNullOrEmpty(branch) || string.IsNullOrEmpty(oid)
            || !IsValidCommitId(oid)
            || (branch == "(detached)" && (oid == "(initial)" || upstream != null))
            || (ahead != null && (upstream == null || oid == "(initial)")))
        {
            throw new CliCommandException("Missing or inconsistent Git branch headers.");
        }
    }

    private static bool IsValidCommitId(string oid)
    {
        return oid == "(initial)" || (oid.Length is 40 or 64 && ContainsOnlyHexDigits(oid));
    }

    private static bool ContainsOnlyHexDigits(string value)
    {
        return value.All(static character => Uri.IsHexDigit(character));
    }
}
