namespace RepoM.Core.Repositories.Scanning;

using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RepoM.Core.Repositories.Model;

public interface IRepositoryFamilyResolver
{
    bool IsEligible(string path, IReadOnlyList<string> roots);

    Task<IReadOnlyList<RepositoryFamily>> ResolveAsync(
        IReadOnlyList<RepositoryInfo> repositories, CancellationToken cancellationToken);
}

public sealed record RepositoryFamily(string PrimaryPath, IReadOnlyList<string> WorktreePaths);
