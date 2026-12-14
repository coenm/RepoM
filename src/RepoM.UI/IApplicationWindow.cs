namespace RepoM.UI;

using System;
using System.Windows;

/// <summary>The window and UI lifecycle activated by the host.</summary>
public interface IApplicationWindow
{
    event EventHandler? Shown;

    Window Window { get; }

    void SetReady();

    void ShowAndActivate();

    void Shutdown();
}
