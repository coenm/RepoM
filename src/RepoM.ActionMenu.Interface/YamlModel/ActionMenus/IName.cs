namespace RepoM.ActionMenu.Interface.YamlModel.ActionMenus;

using System.ComponentModel.DataAnnotations;
using RepoM.ActionMenu.Interface.YamlModel.Templating;

public interface IName
{
    /// <summary>
    /// Name of the menu item.
    /// </summary>
    [Required]
    Text Name { get; }
}