namespace RepoM.ActionMenu.Interface.YamlModel;

using System.ComponentModel.DataAnnotations;
using RepoM.ActionMenu.Interface.YamlModel.Templating;

public interface IMenuAction
{
    /// <summary>
    /// RepositoryAction type.
    /// </summary>
    [Required]
    string Type { get; }

    /// <summary>
    /// Whether the menu item is enabled.
    /// </summary>
    [Predicate(true)]
    public Predicate Active { get; }
}