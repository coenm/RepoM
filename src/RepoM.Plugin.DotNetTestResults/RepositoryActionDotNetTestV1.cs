namespace RepoM.Plugin.DotNetTestResults;

using System.Collections.Generic;
using RepoM.ActionMenu.Interface.ActionMenuFactory;
using RepoM.ActionMenu.Interface.UserInterface;
using RepoM.ActionMenu.Interface.YamlModel;
using RepoM.ActionMenu.Interface.YamlModel.ActionMenus;
using RepoM.ActionMenu.Interface.YamlModel.Templating;
using RepoM.Api.IO.ModuleBasedRepositoryActionProvider.Data;
using RepoM.Core.Plugin.Repository;
using RepoM.Core.Plugin.RepositoryActions;

/// <summary>Run .NET tests for a solution or matching projects with live test results.</summary>
[RepositoryAction(TYPE_VALUE)]
internal sealed class RepositoryActionDotNetTestV1 : IMenuAction, IName
{
    public const string TYPE_VALUE = "dotnet-test@1";

    public string Type
    {
        get => TYPE_VALUE;
        set => _ = value;
    }

    [Text]
    public Text Name { get; set; } = null!;

    [Predicate(true)]
    public Predicate Active { get; set; } = true;

    /// <summary>Solution path. Use either solution or projects.</summary>
    [Text]
    public Text Solution { get; set; } = null!;

    /// <summary>Repository-relative project paths or glob patterns.</summary>
    [PropertyType(typeof(List<string>))]
    public List<Text> Projects { get; set; } = [];

    [Text("Debug")]
    public Text Configuration { get; set; } = null!;

    [Predicate(false)]
    public Predicate NoBuild { get; set; } = false;

    /// <summary>Prepare and dynamically load the bundled MTP reporter.</summary>
    [Predicate(true)]
    public Predicate EnableDynamicRepomReporter { get; set; } = true;

    /// <summary>Additional dotnet test arguments, without the test verb.</summary>
    [Text]
    public Text Arguments { get; set; } = null!;

    public DotNetTestVisualizationOptions VisualizerOptions { get; init; } = new();
}

internal sealed class DotNetTestVisualizationOptions : ProcessVisualizationOptions
{
    public DotNetTestVisualizationOptions()
    {
        ShowOnSuccess = true;
    }
}

public sealed record DotNetTestCommand(string Name, string Solution, IReadOnlyList<string> Projects,
    string Configuration, bool NoBuild, string Arguments, ProcessVisualizationOptions Options,
    bool EnableDynamicRepomReporter = true) : IRepositoryCommand;

internal sealed class RepositoryActionDotNetTestV1Mapper : ActionToRepositoryActionMapperBase<RepositoryActionDotNetTestV1>
{
    protected override async IAsyncEnumerable<UserInterfaceRepositoryActionBase> MapAsync(
        RepositoryActionDotNetTestV1 action, IActionMenuGenerationContext context, IRepository repository)
    {
        var name = await action.Name.RenderAsync(context).ConfigureAwait(false);
        var projects = new List<string>();
        foreach (var project in action.Projects)
        {
            projects.Add(await project.RenderAsync(context).ConfigureAwait(false));
        }

        yield return new UserInterfaceRepositoryAction(name, repository)
        {
            RepositoryCommand = new DotNetTestCommand(name,
                await action.Solution.RenderAsync(context).ConfigureAwait(false), projects,
                await action.Configuration.RenderAsync(context).ConfigureAwait(false),
                await action.NoBuild.EvaluateAsync(context).ConfigureAwait(false),
                await action.Arguments.RenderAsync(context).ConfigureAwait(false),
                action.VisualizerOptions,
                await action.EnableDynamicRepomReporter.EvaluateAsync(context).ConfigureAwait(false)),
        };
    }
}
