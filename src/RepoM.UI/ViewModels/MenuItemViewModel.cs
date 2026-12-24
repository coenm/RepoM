namespace RepoM.UI.ViewModels;

using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

// https://stackoverflow.com/questions/5912687/styling-contextmenu-and-contextmenu-items
// https://learn.microsoft.com/en-us/dotnet/desktop/wpf/controls/contextmenu-styles-and-templates?view=netframeworkdesktop-4.8
// https://itecnote.com/tecnote/wpf-how-to-bind-an-observablecollection-of-viewmodels-to-a-menuitem/
public class MenuItemViewModel : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs _allPropertiesChangedArgs = new(null);
    private static readonly ConcurrentDictionary<string, PropertyChangedEventArgs> _propertyChangedArgs = new();

    public string Header { get; set; } = string.Empty;

    public bool IsCheckable { get; set; }

    public virtual bool IsChecked { get; set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChangedEventArgs args = propertyName is null
            ? _allPropertiesChangedArgs
            : _propertyChangedArgs.GetOrAdd(propertyName, static name => new PropertyChangedEventArgs(name));
        PropertyChanged?.Invoke(this, args);
    }

    protected bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}