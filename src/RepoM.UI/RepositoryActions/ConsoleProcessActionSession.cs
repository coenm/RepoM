namespace RepoM.UI.RepositoryActions;

using System;
using System.Collections.Generic;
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
    private string _statusText;
    private IReadOnlyList<string> _details = [];
    private bool _dirty;
    private bool _stopped;
    private Window? _window;
    private DispatcherTimer? _timer;
    private TextBlock? _status;
    private ListBox? _list;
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

    public void UpdateProgress(string status, IReadOnlyList<string> details)
    {
        lock (_gate)
        {
            if (_stopped)
            {
                return;
            }

            _statusText = status;
            _details = details;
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
        _status = new TextBlock { Text = _statusText, Margin = new Thickness(0, 0, 0, 5), };
        var progress = new ProgressBar { Height = 4, IsIndeterminate = true, Margin = new Thickness(0, 0, 0, 6), };
        _list = new ListBox { MaxHeight = 105, Visibility = Visibility.Collapsed, };
        _outputControl = ConsoleProcessActionVisualizer.CreateOutput("", _options, _window);
        var content = new DockPanel { Margin = new Thickness(12), };
        DockPanel.SetDock(_status, Dock.Top);
        DockPanel.SetDock(progress, Dock.Top);
        DockPanel.SetDock(_list, Dock.Top);
        content.Children.Add(_status);
        content.Children.Add(progress);
        content.Children.Add(_list);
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
        string status;
        IReadOnlyList<string> details;
        lock (_gate)
        {
            if (_stopped || !_dirty)
            {
                return;
            }

            output = _output;
            status = _statusText;
            details = _details;
            _dirty = false;
        }

        _status!.Text = status;
        _list!.ItemsSource = details;
        _list.Visibility = details.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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
