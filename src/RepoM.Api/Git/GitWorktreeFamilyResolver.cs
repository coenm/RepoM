namespace RepoM.Api.Git;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CliCommandException = RepoM.Api.Git.ProcessExecution.GitCommandException;

internal sealed class GitWorktreeFamilyResolver
{
    private readonly GitWorktreeReader _reader;
    private readonly IFileSystem _fileSystem;
    private readonly IRepositoryIgnoreStore _ignoreStore;
    private static readonly StringComparer _pathComparer =
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public GitWorktreeFamilyResolver(GitWorktreeReader reader, IFileSystem fileSystem, IRepositoryIgnoreStore ignoreStore)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _ignoreStore = ignoreStore ?? throw new ArgumentNullException(nameof(ignoreStore));
    }

    public async Task<IReadOnlyList<GitWorktreeFamily>> ResolveAsync(
        IEnumerable<GitRepositoryCandidate> discoveredRepositories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(discoveredRepositories);
        var candidates = new Dictionary<string, GitRepositoryCandidate>(_pathComparer);
        foreach (var candidate in discoveredRepositories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentException.ThrowIfNullOrWhiteSpace(candidate.Path);
            var fullPath = Normalize(candidate.Path);
            if (_fileSystem.Directory.Exists(fullPath) && !_ignoreStore.IsIgnored(fullPath))
            {
                candidates[fullPath] = candidate;
            }
        }

        var visited = new HashSet<string>(_pathComparer);
        var families = new List<GitWorktreeFamily>();
        foreach (var (path, candidate) in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (visited.Contains(path))
            {
                continue;
            }

            IReadOnlyList<GitWorktree> worktrees = await _reader.ReadAsync(path, cancellationToken, candidate.IsBare).ConfigureAwait(false);
            var paths = worktrees.Select(worktree => (Entry: worktree, Path: Normalize(worktree.Path))).ToArray();
            if (!paths.Any(worktree => _pathComparer.Equals(worktree.Path, path)))
            {
                await ValidateSeparateGitDirectoryAsync(path, candidate.IsBare, paths[0], cancellationToken).ConfigureAwait(false);
                // Submodules and separate Git directories report the common Git directory as their primary.
                paths[0] = (paths[0].Entry, path);
            }

            var familyPaths = new HashSet<string>(_pathComparer);
            foreach (var worktreePath in paths.Select(p => p.Path))
            {
                if (!familyPaths.Add(worktreePath))
                {
                    throw new CliCommandException($"Git worktree list contains the path '{worktreePath}' more than once.");
                }

                visited.Add(worktreePath);
            }

            var primary = paths[0];
            if (primary.Entry.IsPrunable || !candidates.ContainsKey(primary.Path))
            {
                continue;
            }

            var children = paths
                .Skip(1)
                .Where(worktree => !worktree.Entry.IsPrunable && candidates.ContainsKey(worktree.Path))
                .Select(worktree => worktree.Path)
                .ToArray();
            families.Add(new GitWorktreeFamily(primary.Path, children));
        }

        return families;
    }

    private async Task ValidateSeparateGitDirectoryAsync(
        string path, bool isBare, (GitWorktree Entry, string Path) primary, CancellationToken cancellationToken)
    {
        var repositoryPaths = isBare || primary.Entry.IsBare
            ? []
            : (await _reader.ReadRepositoryPathsAsync(path, cancellationToken).ConfigureAwait(false))
                .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (repositoryPaths.Length != 2
            || !_pathComparer.Equals(Normalize(repositoryPaths[0]), primary.Path)
            || !_pathComparer.Equals(Normalize(repositoryPaths[1]), path))
        {
            throw new CliCommandException($"Git worktree list does not contain the requested repository '{path}'.");
        }
    }

    private string Normalize(string path)
    {
        return Path.TrimEndingDirectorySeparator(_fileSystem.Path.GetFullPath(path));
    }
}

internal sealed record GitWorktreeFamily(string PrimaryPath, IReadOnlyList<string> WorktreePaths);

internal sealed record GitRepositoryCandidate(string Path, bool IsBare);
