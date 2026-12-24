namespace RepoM.Api.Git;

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Abstractions;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using RepoM.Core.Repositories.Model;
using RepoM.Core.Repositories.Scanning;

public sealed class RepositoryFamilyResolver : IRepositoryFamilyResolver
{
    private readonly GitWorktreeFamilyResolver _resolver;
    private readonly IFileSystem _fileSystem;
    private readonly IRepositoryIgnoreStore _ignoreStore;

    public RepositoryFamilyResolver(IGitCommander commander, IFileSystem fileSystem, IRepositoryIgnoreStore ignoreStore)
    {
        ArgumentNullException.ThrowIfNull(commander);
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _ignoreStore = ignoreStore ?? throw new ArgumentNullException(nameof(ignoreStore));
        _resolver = new GitWorktreeFamilyResolver(new GitWorktreeReader(commander), fileSystem, ignoreStore);
    }

    public bool IsEligible(string path, IReadOnlyList<string> roots)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(roots);
        var fullPath = _fileSystem.Path.GetFullPath(path);
        if (!_fileSystem.Directory.Exists(fullPath) || _ignoreStore.IsIgnored(fullPath))
        {
            return false;
        }

        foreach (var root in roots)
        {
            var relative = _fileSystem.Path.GetRelativePath(_fileSystem.Path.GetFullPath(root), fullPath);
            if (!_fileSystem.Path.IsPathRooted(relative)
                && relative != ".."
                && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                && !relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<IReadOnlyList<RepositoryFamily>> ResolveAsync(
        IReadOnlyList<RepositoryInfo> repositories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(repositories);
        var candidates = repositories.Select(repository => new GitRepositoryCandidate(repository.Path, repository.IsBare));
        IReadOnlyList<GitWorktreeFamily> families = await _resolver.ResolveAsync(candidates, cancellationToken).ConfigureAwait(false);
        return families.Select(family => new RepositoryFamily(family.PrimaryPath, family.WorktreePaths)).ToArray();
    }
}
