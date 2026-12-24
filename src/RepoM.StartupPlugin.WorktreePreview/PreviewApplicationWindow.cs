namespace RepoM.StartupPlugin.WorktreePreview;

using System;
using System.Windows;
using RepoM.UI;

public sealed class PreviewApplicationWindow : IApplicationWindow
{
    public event EventHandler? Shown;

    public Window Window { get; } = new WorktreePreviewWindow();

    public void SetReady()
    {
    }

    public void ShowAndActivate()
    {
        bool wasHidden = !Window.IsVisible;
        Window.Show();
        Window.Activate();
        if (wasHidden && Window.IsVisible)
        {
            Shown?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Shutdown() => Window.Close();
}