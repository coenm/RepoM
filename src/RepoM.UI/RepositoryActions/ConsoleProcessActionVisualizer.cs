namespace RepoM.UI.RepositoryActions;

using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;

public sealed class ConsoleProcessActionVisualizer(IThreadDispatcher dispatcher, ITranslationService translations) : IProcessActionSessionVisualizer
{
    public string Name => "console";

    public IProcessActionVisualizationSession Prepare(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options)
        => new ConsoleProcessActionSession(startInfo, actionName, options, this, dispatcher, translations);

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
        var window = CreateWindow(result.ActionName, options, preferredHeight);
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

        content.Children.Add(CreateOutput(FormatOutput(result), options, window));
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

    internal static Window CreateWindow(string actionName, ProcessVisualizationOptions options, double preferredHeight)
    {
        var mainWindow = Application.Current.MainWindow;
        var background = mainWindow?.TryFindResource("PreviewBackground") as Brush ?? SystemColors.WindowBrush;
        var foreground = mainWindow?.TryFindResource("PreviewForeground") as Brush ?? SystemColors.WindowTextBrush;
        var workArea = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = actionName,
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

        return window;
    }

    internal string FormatOutput(ProcessActionResult result)
        => string.Join(Environment.NewLine + Environment.NewLine,
            new[]
            {
                result.Error,
                result.StandardOutput.Length == 0 ? null : translations.Translate("ProcessVisualizerStdout") + Environment.NewLine + result.StandardOutput,
                result.StandardError.Length == 0 ? null : translations.Translate("ProcessVisualizerStderr") + Environment.NewLine + result.StandardError,
                result.OutputTruncated ? translations.Translate("ProcessVisualizerTruncated") : null,
            }.Where(part => part is not null));

    internal static FrameworkElement CreateOutput(string text, ProcessVisualizationOptions options, Window window)
    {
        if (options.Selectable)
        {
            return new TextBox
            {
                Text = text,
                IsReadOnly = true,
                AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas"),
                Background = window.Background,
                Foreground = window.Foreground,
            };
        }

        return new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = text, FontFamily = new FontFamily("Consolas"), },
        };
    }
}
