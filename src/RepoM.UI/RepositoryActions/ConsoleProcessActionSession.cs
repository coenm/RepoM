namespace RepoM.UI.RepositoryActions;

using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;

public sealed class ConsoleProcessActionSession : IProcessActionVisualizationSession
{
    private readonly Lock _gate = new();
    private readonly ConsoleProcessActionVisualizer _visualizer;
    private readonly IThreadDispatcher _dispatcher;
    private readonly ProcessVisualizationOptions _options;
    private ProcessActionResult _output;
    private readonly string _statusText;
    private bool _dirty;
    private bool _stopped;
    private Window? _window;
    private DispatcherTimer? _timer;
    private FrameworkElement? _outputControl;

    public ConsoleProcessActionSession(ProcessStartInfo startInfo, string actionName, ProcessVisualizationOptions options,
        ConsoleProcessActionVisualizer visualizer, IThreadDispatcher dispatcher, ITranslationService translations)
    {
        _visualizer = visualizer;
        _dispatcher = dispatcher;
        _options = options;
        _output = new ProcessActionResult(actionName, startInfo.WorkingDirectory, null, "", "", false, null);
        _statusText = translations.Translate("ProcessVisualizerRunning");
        if (options.ShowOnSuccess && options.ShowOnFailure)
        {
            dispatcher.Invoke(CreateWindow);
        }
    }

    public void UpdateOutput(string text, bool isStandardError, bool truncated)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _output = isStandardError
                ? _output with { StandardError = text, OutputTruncated = _output.OutputTruncated || truncated, }
                : _output with { StandardOutput = text, OutputTruncated = _output.OutputTruncated || truncated, };
            _dirty = true;
        }
    }

    public void Show(ProcessActionResult result)
    {
        Dispose();
        _visualizer.Show(result, _options);
    }

    private void CreateWindow()
    {
        _window = ConsoleProcessActionVisualizer.CreateWindow(_output.ActionName, _options, 380);
        var status = new TextBlock { Text = _statusText, Margin = new Thickness(0, 0, 0, 5), };
        var progress = new ProgressBar { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 6), };
        _outputControl = ConsoleProcessActionVisualizer.CreateOutput("", _options, _window);
        var content = new DockPanel { Margin = new Thickness(12), };
        DockPanel.SetDock(status, Dock.Top);
        DockPanel.SetDock(progress, Dock.Top);
        content.Children.Add(status);
        content.Children.Add(progress);
        content.Children.Add(_outputControl);
        _window.Content = content;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100), };
        _timer.Tick += (_, _) => Refresh();
        _window.Closed += (_, _) =>
        {
            lock (_gate)
            {
                _stopped = true;
            }

            _timer.Stop();
        };
        _window.Show();
        _timer.Start();
    }

    private void Refresh()
    {
        ProcessActionResult output;
        lock (_gate)
        {
            if (_stopped || !_dirty)
            {
                return;
            }

            output = _output;
            _dirty = false;
        }

        var text = _visualizer.FormatOutput(output);
        switch (_outputControl)
        {
            case TextBox textBox:
                bool followText = textBox.VerticalOffset >= textBox.ExtentHeight - textBox.ViewportHeight;
                textBox.Text = text;
                if (followText)
                {
                    textBox.ScrollToEnd();
                }

                break;
            case ScrollViewer { Content: TextBlock textBlock, } scroll:
                bool followScroll = scroll.VerticalOffset >= scroll.ScrollableHeight;
                textBlock.Text = text;
                if (followScroll)
                {
                    scroll.ScrollToEnd();
                }

                break;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stopped = true;
        }

        if (_options.ShowOnSuccess && _options.ShowOnFailure)
        {
            _dispatcher.Invoke(() =>
            {
                _timer?.Stop();
                _window?.Close();
                _window = null;
            });
        }
    }
}
