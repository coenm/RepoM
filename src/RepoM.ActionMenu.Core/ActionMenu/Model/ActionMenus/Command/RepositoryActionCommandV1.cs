namespace RepoM.ActionMenu.Core.ActionMenu.Model.ActionMenus.Command;

using System.ComponentModel.DataAnnotations;
using RepoM.ActionMenu.Core.Yaml.Model.Templating;
using RepoM.ActionMenu.Interface.YamlModel;
using RepoM.ActionMenu.Interface.YamlModel.ActionMenus;
using RepoM.ActionMenu.Interface.YamlModel.Templating;
using RepoM.Core.Plugin.RepositoryActions;

/// <summary>
/// Action to excute a command (related to the repository)
/// </summary>
/// <example>
/// <snippet name='command@1-scenario01' mode='snippet' />
/// </example>
[RepositoryAction(TYPE_VALUE)]
internal sealed class RepositoryActionCommandV1 : IMenuAction, IName
{
    public const string TYPE_VALUE = "command@1";
    internal const string EXAMPLE_1 = TYPE_VALUE + "-scenario01";

    public string Type
    {
        get => TYPE_VALUE;
        set => _ = value;
    }

    /// <inheritdoc cref="IName.Name"/>
    [Text]
    public Text Name { get; set; } = null!;

    /// <inheritdoc cref="IMenuAction.Active"/>
    [Predicate(true)]
    public Predicate Active { get; set; } = new ScribanPredicate();

    /// <summary>
    /// The command to execute.
    /// </summary>
    [Required]
    [Text]
    public Text Command { get; set; } = new ScribanText();

    /// <summary>
    /// Arguments for the command.
    /// </summary>
    [Text]
    public Text Arguments { get; set; } = new ScribanText();

    /// <summary>Optional visualizer template. An empty result starts the process without visualization.</summary>
    [Text]
    public Text Visualizer { get; set; } = new ScribanText();

    /// <summary>Display options for the configured visualizer.</summary>
    public ProcessVisualizationOptions? VisualizerOptions { get; init; }

    public override string ToString()
    {
        return $"({TYPE_VALUE}) {Name}";
    }
}