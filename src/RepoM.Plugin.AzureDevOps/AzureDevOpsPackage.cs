namespace RepoM.Plugin.AzureDevOps;

using System;
using System.Threading.Tasks;
using JetBrains.Annotations;
using Microsoft.Extensions.Logging;
using RepoM.ActionMenu.Interface.Scriban;
using RepoM.ActionMenu.Interface.SimpleInjector;
using RepoM.Core.Plugin;
using RepoM.Core.Plugin.RepositoryActions;
using RepoM.Core.Plugin.RepositoryFiltering;
using RepoM.Plugin.AzureDevOps.ActionMenu.Context;
using RepoM.Plugin.AzureDevOps.Internal;
using RepoM.Plugin.AzureDevOps.PersistentConfiguration;
using RepoM.Plugin.AzureDevOps.RepositoryCommands;
using RepoM.Plugin.AzureDevOps.RepositoryFiltering;
using SimpleInjector;

[UsedImplicitly]
public class AzureDevOpsPackage : IPackage
{
    public string Name => "AzureDevOpsPackage"; // do not change this name, it is part of the persistant filename

    public async Task RegisterServicesAsync(Container container, IPackageConfiguration packageConfiguration)
    {
        await ExtractAndRegisterConfiguration(container, packageConfiguration).ConfigureAwait(false);
        RegisterServices(container);
    }

    private static async Task ExtractAndRegisterConfiguration(Container container, IPackageConfiguration packageConfiguration)
    {
        var version = await packageConfiguration.GetConfigurationVersionAsync().ConfigureAwait(false);

        AzureDevopsConfigV2? config = null;
        if (version == CurrentConfigVersion.VERSION)
        {
            config = await packageConfiguration.LoadConfigurationAsync<AzureDevopsConfigV2>().ConfigureAwait(false)
                ?? throw new InvalidOperationException("Could not load Azure DevOps configuration version 2.");
        }
        else if (version == AzureDevopsConfigV1.VERSION)
        {
            var previous = await packageConfiguration.LoadConfigurationAsync<AzureDevopsConfigV1>().ConfigureAwait(false)
                ?? throw new InvalidOperationException("Could not migrate Azure DevOps configuration version 1.");
            config = new AzureDevopsConfigV2 { BaseUrl = previous.BaseUrl, PersonalAccessToken = previous.PersonalAccessToken, };
            await packageConfiguration.PersistConfigurationAsync(config, CurrentConfigVersion.VERSION).ConfigureAwait(false);
        }

        config ??= await PersistDefaultConfigAsync(packageConfiguration).ConfigureAwait(false);

        container.RegisterInstance<IAzureDevopsConfiguration>(new AzureDevopsConfiguration(config));
    }

    private static void RegisterServices(Container container)
    {
        container.RegisterActionMenuType<ActionMenu.Model.ActionMenus.CreatePullRequest.RepositoryActionAzureDevOpsCreatePullRequestV1>();
        container.RegisterActionMenuMapper<ActionMenu.Model.ActionMenus.CreatePullRequest.RepositoryActionAzureDevOpsCreatePullRequestV1Mapper>(Lifestyle.Singleton);

        container.RegisterActionMenuType<ActionMenu.Model.ActionMenus.CreatePullRequest.RepositoryActionAzureDevOpsCreatePullRequestV2>();
        container.RegisterActionMenuMapper<ActionMenu.Model.ActionMenus.CreatePullRequest.RepositoryActionAzureDevOpsCreatePullRequestV2Mapper>(Lifestyle.Singleton);

        container.Register<IAzureDevOpsPullRequestService, AzureDevOpsPullRequestService>(Lifestyle.Singleton);

        container.Collection.Append<IModule, AzureDevOpsModule>(Lifestyle.Singleton);
        container.Collection.Append<IQueryMatcher>(() => new HasPullRequestsMatcher(
            container.GetInstance<IAzureDevOpsPullRequestService>(), container.GetInstance<ILogger>(), true), Lifestyle.Singleton);

        // action executor
        container.Register<ICommandExecutor<CreatePullRequestRepositoryCommand>, CreatePullRequestRepositoryCommandExecutor>(Lifestyle.Singleton);

        container.Collection.Append<ITemplateContextRegistration, AzureDevopsVariables>(Lifestyle.Singleton);
    }

    /// <remarks>This method is used by reflection to generate documentation file</remarks>
    private static async Task<AzureDevopsConfigV2> PersistDefaultConfigAsync(IPackageConfiguration packageConfiguration)
    {
        var config = AzureDevopsConfigV2.CreateDefault();
        await packageConfiguration.PersistConfigurationAsync(config, CurrentConfigVersion.VERSION).ConfigureAwait(false);
        return config;
    }
}