namespace RepoM.UI.RepositoryActions;

using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;

public sealed class ConsoleProcessActionVisualizer(IThreadDispatcher dispatcher, ITranslationService translations) : IProcessActionVisualizer
{
    public string Name => "console";

    public void Show(ProcessActionResult result, ProcessVisualizationOptions options)
    {
        Show(result, options, null);
    }

    /// <summary>Shows the console with an optional header created on the UI thread.</summary>
    public void Show(ProcessActionResult result, ProcessVisualizationOptions options, Func<FrameworkElement>? createHeader, double preferredHeight = 280)
    {
        dispatcher.Invoke(() => ShowWindow(result, options, createHeader, preferredHeight));
    }

    private void ShowWindow(ProcessActionResult result, ProcessVisualizationOptions options, Func<FrameworkElement>? createHeader, double preferredHeight)
    {
        var mainWindow = Application.Current.MainWindow;
        var background = mainWindow?.TryFindResource("PreviewBackground") as Brush ?? SystemColors.WindowBrush;
        var foreground = mainWindow?.TryFindResource("PreviewForeground") as Brush ?? SystemColors.WindowTextBrush;
        var workArea = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = result.ActionName,
            Width = Math.Min(520, workArea.Width),
            Height = Math.Min(preferredHeight, workArea.Height),
            ShowActivated = false,
            ShowInTaskbar = false,
            Opacity = options.Opacity,
            Background = background,
            Foreground = foreground,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        window.Left = workArea.Right - window.Width - 12;
        window.Top = workArea.Bottom - window.Height - 12;

        var status = result.ExitCode is int exitCode
            ? translations.Translate("ProcessVisualizerExitCode", exitCode)
            : translations.Translate("ProcessVisualizerStartFailed");
        var summary = new TextBlock
        {
            Text = $"{status}  |  {result.RepositoryPath}",
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 0, 0, 8),
        };
        var content = new DockPanel { Margin = new Thickness(12), };
        DockPanel.SetDock(summary, Dock.Top);
        content.Children.Add(summary);
        if (createHeader is not null)
        {
            var header = createHeader();
            DockPanel.SetDock(header, Dock.Top);
            content.Children.Add(header);
        }

        var text = string.Join(Environment.NewLine + Environment.NewLine,
            new[]
            {
                result.Error,
                result.StandardOutput.Length == 0 ? null : translations.Translate("ProcessVisualizerStdout") + Environment.NewLine + result.StandardOutput,
                result.StandardError.Length == 0 ? null : translations.Translate("ProcessVisualizerStderr") + Environment.NewLine + result.StandardError,
                result.OutputTruncated ? translations.Translate("ProcessVisualizerTruncated") : null,
            }.Where(part => part is not null));
        if (options.Selectable)
        {
            content.Children.Add(new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                Background = background,
                Foreground = foreground,
            });
        }
        else
        {
            content.Children.Add(new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new TextBlock { Text = text, FontFamily = new FontFamily("Consolas"), },
            });
        }

        window.Content = content;
        window.Show();
        if (options.CloseAfterSeconds > 0)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(options.CloseAfterSeconds), };
            timer.Tick += (_, _) => window.Close();
            window.Closed += (_, _) => timer.Stop();
            timer.Start();
        }
    }
}
