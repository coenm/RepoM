namespace RepoM.Plugin.DotNetTestResults;

using System.Threading.Tasks;
using RepoM.ActionMenu.Interface.SimpleInjector;
using RepoM.Core.Plugin;
using RepoM.Core.Plugin.RepositoryActions;
using SimpleInjector;

public sealed class DotNetTestResultsPackage : IPackage
{
    public string Name => "DotNetTestResultsPackage";

    public Task RegisterServicesAsync(Container container, IPackageConfiguration packageConfiguration)
    {
        container.RegisterActionMenuType<RepositoryActionDotNetTestV1>();
        container.RegisterActionMenuMapper<RepositoryActionDotNetTestV1Mapper>(Lifestyle.Singleton);
        container.Register<ICommandExecutor<DotNetTestCommand>, DotNetTestCommandExecutor>(Lifestyle.Singleton);
        container.RegisterSingleton<MtpTestVisualizer>();
        container.Collection.Append<IProcessActionVisualizer>(() => container.GetInstance<MtpTestVisualizer>(), Lifestyle.Singleton);
        return Task.CompletedTask;
    }
}
