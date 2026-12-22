namespace RepoM.Api.Git;

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CliCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

internal sealed class GitWorktreeReader
{
    private readonly IGitCommander _gitCommander;

    public GitWorktreeReader(IGitCommander gitCommander)
    {
        _gitCommander = gitCommander ?? throw new ArgumentNullException(nameof(gitCommander));
    }

    public async Task<IReadOnlyList<GitWorktree>> ReadAsync(string repositoryPath, CancellationToken cancellationToken, bool isBare = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repositoryPath);
        var output = isBare
            ? await _gitCommander.CommandInGitDirectoryAsync(
                repositoryPath, cancellationToken, "worktree", "list", "--porcelain", "-z").ConfigureAwait(false)
            : await _gitCommander.CommandAsync(
                repositoryPath, cancellationToken, "worktree", "list", "--porcelain", "-z").ConfigureAwait(false);
        ArgumentNullException.ThrowIfNull(output);
        return Parse(output, cancellationToken);
    }

    public Task<string> ReadRepositoryPathsAsync(string repositoryPath, CancellationToken cancellationToken)
    {
        return _gitCommander.CommandAsync(repositoryPath, cancellationToken,
            "rev-parse", "--path-format=absolute", "--git-common-dir", "--show-toplevel");
    }

    internal static IReadOnlyList<GitWorktree> Parse(ReadOnlySpan<char> output, CancellationToken cancellationToken)
    {
        var worktrees = new List<GitWorktree>();
        var position = 0;
        while (position < output.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            worktrees.Add(ParseWorktree(output, ref position, worktrees.Count == 0, cancellationToken));
        }

        if (worktrees.Count == 0)
        {
            throw new CliCommandException("Git worktree list returned no primary repository.");
        }

        return worktrees;
    }

    private static GitWorktree ParseWorktree(ReadOnlySpan<char> output, ref int position, bool isPrimary, CancellationToken cancellationToken)
    {
        ReadOnlySpan<char> pathRecord = ReadRecord(output, ref position);
        if (!pathRecord.StartsWith("worktree ", StringComparison.Ordinal) || pathRecord.Length == 9)
        {
            throw new CliCommandException("Invalid Git worktree path record.");
        }

        string path = pathRecord[9..].ToString();
        string? branch = null;
        var isBare = false;
        var isDetached = false;
        var isLocked = false;
        var isPrunable = false;
       
        while (position < output.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<char> record = ReadRecord(output, ref position);
            if (record.Length == 0)
            {
                return new GitWorktree(path, branch, isPrimary, isBare, isDetached, isLocked, isPrunable);
            }

            if (record.StartsWith("worktree ", StringComparison.Ordinal))
            {
                throw new CliCommandException("Missing Git worktree record separator.");
            }

            if (record.StartsWith("branch ", StringComparison.Ordinal))
            {
                if (branch != null || record.Length == 7)
                {
                    throw new CliCommandException("Invalid Git worktree branch record.");
                }

                branch = record[7..].ToString();
            }
            else if (record is "bare")
            {
                isBare = true;
            }
            else if (record is "detached")
            {
                isDetached = true;
            }
            else if (record is "locked" || record.StartsWith("locked ", StringComparison.Ordinal))
            {
                isLocked = true;
            }
            else if (record is "prunable" || record.StartsWith("prunable ", StringComparison.Ordinal))
            {
                isPrunable = true;
            }
        }

        throw new CliCommandException("Incomplete Git worktree list output.");
    }

    private static ReadOnlySpan<char> ReadRecord(ReadOnlySpan<char> output, ref int position)
    {
        var end = output[position..].IndexOf('\0');
        if (end < 0)
        {
            throw new CliCommandException("Invalid NUL-delimited Git worktree list output.");
        }

        ReadOnlySpan<char> record = output.Slice(position, end);
        position += end + 1;
        return record;
    }
}

internal sealed record GitWorktree(
    string Path,
    string? Branch,
    bool IsPrimary,
    bool IsBare,
    bool IsDetached,
    bool IsLocked,
    bool IsPrunable);
