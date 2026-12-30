namespace RepoM.Plugin.DotNetTestResults;

using System.Threading.Tasks;
using RepoM.Core.Plugin;
using RepoM.Core.Plugin.RepositoryActions;
using SimpleInjector;

public sealed class DotNetTestResultsPackage : IPackage
{
    public string Name => "DotNetTestResultsPackage";

    public Task RegisterServicesAsync(Container container, IPackageConfiguration packageConfiguration)
    {
        container.Collection.Append<IProcessActionVisualizer, MtpTestVisualizer>(Lifestyle.Singleton);
        return Task.CompletedTask;
    }
}
