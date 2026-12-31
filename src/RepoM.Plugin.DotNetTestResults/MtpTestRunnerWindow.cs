namespace RepoM.Plugin.DotNetTestResults;

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using RepoM.Api.Common;
using RepoM.Core.Plugin.RepositoryActions;

/// <summary>A snapshot of a (running or completed) test run, rendered by <see cref="MtpTestRunnerWindow"/>.</summary>
internal sealed record MtpRunSnapshot(ProcessActionResult Output, IReadOnlyList<MtpTestResult> Tests, MtpTestSummary? Summary, bool Running);

/// <summary>Test runner window modelled after the ReSharper unit test session: a result tree with per-test details.</summary>
internal sealed class MtpTestRunnerWindow
{
    private static readonly Brush _passed = Freeze(new SolidColorBrush(Color.FromRgb(46, 160, 67)));
    private static readonly Brush _failed = Freeze(new SolidColorBrush(Color.FromRgb(218, 54, 51)));
    private static readonly Brush _skipped = Freeze(new SolidColorBrush(Color.FromRgb(128, 135, 143)));
    private static readonly Brush _running = Freeze(new SolidColorBrush(Color.FromRgb(47, 129, 247)));

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, MtpTestRunnerWindow> _runners = [];

    private readonly ITranslationService _translations;
    private readonly ProcessVisualizationOptions _options;
    private readonly Dictionary<string, TreeViewItem> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _signatures = new(StringComparer.Ordinal);
    private readonly Dictionary<MtpTestOutcome, (RadioButton Button, TextBlock Text)> _filters = [];
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly DispatcherTimer _clock;
    private readonly Border _statusGlyph;
    private readonly Grid _outcomeBar;
    private readonly ProgressBar _activity;
    private readonly TextBlock _waiting;
    private readonly TextBlock _detailsSubtitle;
    private readonly FrameworkElement _testsView;
    private readonly RadioButton _testsTab;
    private readonly RadioButton _outputTab;
    private readonly RadioButton _allFilter;
    private readonly TextBlock _allFilterText;
    private DispatcherTimer? _autoClose;
    private MtpRunSnapshot? _snapshot;
    private IReadOnlyList<MtpTestNode> _roots = [];
    private MtpTestOutcome? _filter;
    private string _search = string.Empty;
    private bool _completed;

    public MtpTestRunnerWindow(string actionName, ProcessVisualizationOptions options, ITranslationService translations)
    {
        _translations = translations;
        _options = options;
        Window = CreateWindow(actionName, options);
        _runners.AddOrUpdate(Window, this);

        _statusGlyph = CreateGlyph(MtpTestOutcome.Running, 18);
        Status = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, };
        Info = new TextBlock { Opacity = 0.75, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), };
        var statusText = new StackPanel { Margin = new Thickness(8, 0, 0, 0), };
        statusText.Children.Add(Status);
        statusText.Children.Add(Info);
        var header = new DockPanel();
        DockPanel.SetDock(_statusGlyph, Dock.Left);
        _statusGlyph.VerticalAlignment = VerticalAlignment.Top;
        _statusGlyph.Margin = new Thickness(0, 1, 0, 0);
        header.Children.Add(_statusGlyph);
        header.Children.Add(statusText);

        _outcomeBar = new Grid { Height = 8, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed, };
        _activity = new ProgressBar { Height = 3, IsIndeterminate = true, Margin = new Thickness(0, 4, 0, 0), };

        var toolbar = new DockPanel { Margin = new Thickness(0, 8, 0, 6), LastChildFill = false, };
        _testsTab = CreateToggle(translations.Translate("MtpRunnerTestsTab"));
        _outputTab = CreateToggle(translations.Translate("MtpRunnerOutputTab"));
        _testsTab.IsChecked = true;
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0), };
        tabs.Children.Add(_testsTab);
        tabs.Children.Add(_outputTab);
        DockPanel.SetDock(tabs, Dock.Left);
        toolbar.Children.Add(tabs);

        var filters = new StackPanel { Orientation = Orientation.Horizontal, };
        _allFilterText = new TextBlock();
        _allFilter = CreateToggle(_allFilterText);
        _allFilter.IsChecked = true;
        _allFilter.Checked += (_, _) => SetFilter(null);
        filters.Children.Add(_allFilter);
        foreach (var outcome in new[] { MtpTestOutcome.Failed, MtpTestOutcome.Passed, MtpTestOutcome.Skipped, MtpTestOutcome.Running, })
        {
            var text = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 0, 0), };
            var content = new StackPanel { Orientation = Orientation.Horizontal, };
            content.Children.Add(CreateGlyph(outcome, 12));
            content.Children.Add(text);
            var button = CreateToggle(content);
            button.Checked += (_, _) => SetFilter(outcome);
            _filters[outcome] = (button, text);
            filters.Children.Add(button);
        }

        DockPanel.SetDock(filters, Dock.Left);
        toolbar.Children.Add(filters);

        var collapse = CreateButton(translations.Translate("MtpRunnerCollapseAll"), () => SetExpanded(false));
        var expand = CreateButton(translations.Translate("MtpRunnerExpandAll"), () => SetExpanded(true));
        DockPanel.SetDock(collapse, Dock.Right);
        DockPanel.SetDock(expand, Dock.Right);
        toolbar.Children.Add(collapse);
        toolbar.Children.Add(expand);
        var search = CreateSearchBox(translations.Translate("MtpRunnerSearch"));
        DockPanel.SetDock(search, Dock.Right);
        toolbar.Children.Add(search);

        Tree = new TreeView
        {
            Background = Brushes.Transparent,
            Foreground = Window.Foreground,
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(Tree, translations.Translate("MtpRunnerTestsTab"));
        // The default item style uses the system text colour, which is unreadable on the dark theme.
        // A style setter (unlike a local value) still lets the selection triggers of the template win.
        var itemStyle = new Style(typeof(TreeViewItem));
        itemStyle.Setters.Add(new Setter(Control.ForegroundProperty, Window.Foreground));
        Tree.Resources.Add(typeof(TreeViewItem), itemStyle);
        Tree.SelectedItemChanged += (_, _) => RenderDetails();
        _waiting = new TextBlock
        {
            Text = translations.Translate("MtpRunnerWaiting"),
            Opacity = 0.7,
            Margin = new Thickness(8),
            TextWrapping = TextWrapping.Wrap,
            IsHitTestVisible = false,
        };
        var treeHost = new Grid();
        treeHost.Children.Add(Tree);
        treeHost.Children.Add(_waiting);

        DetailsTitle = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, };
        _detailsSubtitle = new TextBlock { Opacity = 0.75, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6), };
        Details = CreateText(options.Selectable, Window);
        var details = new DockPanel { Margin = new Thickness(8, 0, 0, 0), };
        DockPanel.SetDock(DetailsTitle, Dock.Top);
        DockPanel.SetDock(_detailsSubtitle, Dock.Top);
        details.Children.Add(DetailsTitle);
        details.Children.Add(_detailsSubtitle);
        details.Children.Add(Details);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(11, GridUnitType.Star), MinWidth = 150, });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(9, GridUnitType.Star), MinWidth = 150, });
        var splitter = new GridSplitter
        {
            Width = 5,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            Background = Freeze(new SolidColorBrush(Color.FromArgb(48, 128, 135, 143))),
        };
        Grid.SetColumn(splitter, 1);
        Grid.SetColumn(details, 2);
        split.Children.Add(treeHost);
        split.Children.Add(splitter);
        split.Children.Add(details);
        _testsView = split;

        Output = CreateText(options.Selectable, Window);
        Output.Visibility = Visibility.Collapsed;
        _testsTab.Checked += (_, _) => ShowView(tests: true);
        _outputTab.Checked += (_, _) => ShowView(tests: false);

        var root = new DockPanel { Margin = new Thickness(12), };
        foreach (var top in new FrameworkElement[] { header, _outcomeBar, _activity, toolbar, })
        {
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
        }

        var body = new Grid();
        body.Children.Add(_testsView);
        body.Children.Add(Output);
        root.Children.Add(body);
        Window.Content = root;
        RenderDetails();

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1), };
        _clock.Tick += (_, _) => RenderInfo();
        Window.Closed += (_, _) =>
        {
            _clock.Stop();
            _autoClose?.Stop();
            IsClosed = true;
        };
        // Any interaction means the user is reading the results; do not close the window underneath them.
        Window.PreviewMouseDown += (_, _) => _autoClose?.Stop();
        Window.PreviewKeyDown += (_, _) => _autoClose?.Stop();
    }

    public Window Window { get; }

    public bool IsClosed { get; private set; }

    internal TextBlock Status { get; }

    internal TextBlock Info { get; }

    internal TreeView Tree { get; }

    internal TextBlock DetailsTitle { get; }

    internal FrameworkElement Details { get; }

    internal FrameworkElement Output { get; }

    internal ProgressBar Activity => _activity;

    internal Grid OutcomeBar => _outcomeBar;

    internal bool IsOutputVisible => Output.Visibility == Visibility.Visible;

    internal static MtpTestRunnerWindow? From(Window window) => _runners.TryGetValue(window, out var runner) ? runner : null;

    internal IEnumerable<TreeViewItem> Items() => _items.Values;

    internal static string TextOf(FrameworkElement view) => view switch
    {
        TextBox box => box.Text,
        ScrollViewer { Content: TextBlock block, } => block.Text,
        _ => string.Empty,
    };

    internal void SelectFilter(MtpTestOutcome? outcome)
    {
        if (outcome is { } value)
        {
            _filters[value].Button.IsChecked = true;
        }
        else
        {
            _allFilter.IsChecked = true;
        }
    }

    internal void Search(string text)
    {
        _search = text.Trim();
        ApplyFilter();
    }

    public void Show()
    {
        Window.Show();
        if (!_completed)
        {
            _clock.Start();
        }
    }

    public void Update(MtpRunSnapshot snapshot)
    {
        if (IsClosed || _completed)
        {
            return;
        }

        Render(snapshot);
    }

    public void Complete(MtpRunSnapshot snapshot)
    {
        if (IsClosed)
        {
            return;
        }

        _completed = true;
        _clock.Stop();
        Render(snapshot with { Running = false, });
        if (_roots.Count == 0)
        {
            _outputTab.IsChecked = true;
        }
        else if (Tree.SelectedItem is null && FirstFailure(_roots) is { } failure)
        {
            Select(failure);
        }

        if (_options.CloseAfterSeconds > 0)
        {
            _autoClose = new DispatcherTimer { Interval = TimeSpan.FromSeconds(_options.CloseAfterSeconds), };
            _autoClose.Tick += (_, _) => Window.Close();
            _autoClose.Start();
        }
    }

    public void Close()
    {
        if (!IsClosed)
        {
            Window.Close();
        }
    }

    private void Render(MtpRunSnapshot snapshot)
    {
        _snapshot = snapshot;
        _roots = MtpTestTree.Build(snapshot.Tests);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Sync(Tree.Items, _roots, seen);
        foreach (var stale in _items.Keys.Where(key => !seen.Contains(key)).ToArray())
        {
            _items.Remove(stale);
            _signatures.Remove(stale);
        }

        _waiting.Visibility = _roots.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _waiting.Text = _translations.Translate(snapshot.Running ? "MtpRunnerWaiting" : "MtpRunnerNoTests");
        ApplyFilter();
        RenderStatus(snapshot);
        RenderInfo();
        RenderOutput(snapshot.Output);
        RenderDetails();
    }

    private MtpTestCounts Counts(MtpRunSnapshot snapshot)
    {
        if (_roots.Count > 0)
        {
            return _roots.Aggregate(default(MtpTestCounts), (sum, node) => sum + node.Counts);
        }

        return snapshot.Summary is { } summary ? new MtpTestCounts(summary.Passed, summary.Failed, summary.Skipped, 0, 0) : default;
    }

    private void RenderStatus(MtpRunSnapshot snapshot)
    {
        var counts = Counts(snapshot);
        MtpTestOutcome outcome;
        if (snapshot.Running)
        {
            outcome = MtpTestOutcome.Running;
            Status.Text = counts.Total == 0
                ? _translations.Translate("ProcessVisualizerRunning")
                : _translations.Translate("MtpTestsCompleted", counts.Completed);
        }
        else if (snapshot.Output.ExitCode is null)
        {
            outcome = MtpTestOutcome.Failed;
            Status.Text = string.IsNullOrWhiteSpace(snapshot.Output.Error)
                ? _translations.Translate("ProcessVisualizerStartFailed")
                : snapshot.Output.Error;
        }
        else if (counts.Failed > 0)
        {
            outcome = MtpTestOutcome.Failed;
            Status.Text = _translations.Translate("MtpRunnerStatusFailed", counts.Failed, counts.Total);
        }
        else if (counts.Total == 0)
        {
            outcome = snapshot.Output.Succeeded ? MtpTestOutcome.Skipped : MtpTestOutcome.Failed;
            Status.Text = _translations.Translate("MtpRunnerNoTests");
        }
        else if (!snapshot.Output.Succeeded)
        {
            outcome = MtpTestOutcome.Failed;
            Status.Text = _translations.Translate("MtpRunnerStatusRunFailed");
        }
        else
        {
            outcome = MtpTestOutcome.Passed;
            Status.Text = _translations.Translate("MtpRunnerStatusPassed", counts.Passed, counts.Total);
        }

        UpdateGlyph(_statusGlyph, outcome);
        _activity.Visibility = snapshot.Running ? Visibility.Visible : Visibility.Collapsed;
        RenderOutcomeBar(counts);

        _allFilterText.Text = _translations.Translate("MtpRunnerFilterAll", counts.Total);
        _filters[MtpTestOutcome.Failed].Text.Text = _translations.Translate("MtpSummaryFailed", counts.Failed);
        _filters[MtpTestOutcome.Passed].Text.Text = _translations.Translate("MtpSummaryPassed", counts.Passed);
        _filters[MtpTestOutcome.Skipped].Text.Text = _translations.Translate("MtpSummarySkipped", counts.Skipped);
        _filters[MtpTestOutcome.Running].Text.Text = _translations.Translate("MtpRunnerFilterRunning", counts.Running + counts.Pending);
        var running = _filters[MtpTestOutcome.Running].Button;
        running.Visibility = snapshot.Running || counts.Running + counts.Pending > 0 || running.IsChecked == true
            ? Visibility.Visible
            : Visibility.Collapsed;
        bool hasTests = _roots.Count > 0;
        _allFilter.IsEnabled = hasTests;
        foreach (var (button, _) in _filters.Values)
        {
            button.IsEnabled = hasTests;
        }
    }

    private void RenderInfo()
    {
        if (_snapshot is not { } snapshot)
        {
            return;
        }

        var parts = new List<string>();
        if (!snapshot.Running && snapshot.Output.ExitCode is int exitCode)
        {
            parts.Add(_translations.Translate("ProcessVisualizerExitCode", exitCode));
        }

        if (snapshot.Summary is { RunErrors: > 0, } errors)
        {
            parts.Add(_translations.Translate("MtpSummaryRunErrors", errors.RunErrors));
        }

        parts.Add(_translations.Translate("MtpRunnerDuration",
            !snapshot.Running && snapshot.Summary is { } summary ? summary.Duration : FormatDuration(DateTime.UtcNow - _started)));
        if (!string.IsNullOrEmpty(snapshot.Output.RepositoryPath))
        {
            parts.Add(snapshot.Output.RepositoryPath);
        }

        Info.Text = string.Join("  |  ", parts);
    }

    private void RenderOutcomeBar(MtpTestCounts counts)
    {
        _outcomeBar.Children.Clear();
        _outcomeBar.ColumnDefinitions.Clear();
        var segments = new[]
        {
            (Count: counts.Passed, Brush: _passed, Label: _translations.Translate("MtpSummaryPassed", counts.Passed)),
            (Count: counts.Failed, Brush: _failed, Label: _translations.Translate("MtpSummaryFailed", counts.Failed)),
            (Count: counts.Skipped, Brush: _skipped, Label: _translations.Translate("MtpSummarySkipped", counts.Skipped)),
            (Count: counts.Running + counts.Pending, Brush: _running, Label: _translations.Translate("MtpRunnerFilterRunning", counts.Running + counts.Pending)),
        }.Where(segment => segment.Count > 0).ToArray();
        _outcomeBar.Visibility = segments.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(_outcomeBar, string.Join(", ", segments.Select(segment => segment.Label)));
        for (int index = 0; index < segments.Length; index++)
        {
            var (count, brush, label) = segments[index];
            _outcomeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star), });
            double left = index == 0 ? 4 : 0;
            double right = index == segments.Length - 1 ? 4 : 0;
            var segment = new Border { Background = brush, CornerRadius = new CornerRadius(left, right, right, left), ToolTip = label, };
            Grid.SetColumn(segment, index);
            _outcomeBar.Children.Add(segment);
        }
    }

    private void RenderOutput(ProcessActionResult output)
    {
        var text = string.Join(Environment.NewLine + Environment.NewLine,
            new[]
            {
                output.Error,
                output.StandardOutput.Length == 0 ? null : _translations.Translate("ProcessVisualizerStdout") + Environment.NewLine + output.StandardOutput,
                output.StandardError.Length == 0 ? null : _translations.Translate("ProcessVisualizerStderr") + Environment.NewLine + output.StandardError,
                output.OutputTruncated ? _translations.Translate("ProcessVisualizerTruncated") : null,
            }.Where(part => part is not null));
        if (TextOf(Output) == text)
        {
            return;
        }

        switch (Output)
        {
            case TextBox box:
                bool followText = box.VerticalOffset >= box.ExtentHeight - box.ViewportHeight - 1;
                box.Text = text;
                if (followText)
                {
                    box.ScrollToEnd();
                }

                break;
            case ScrollViewer { Content: TextBlock block, } scroll:
                bool followScroll = scroll.VerticalOffset >= scroll.ScrollableHeight - 1;
                block.Text = text;
                if (followScroll)
                {
                    scroll.ScrollToEnd();
                }

                break;
        }
    }

    private void Sync(ItemCollection target, IReadOnlyList<MtpTestNode> nodes, HashSet<string> seen)
    {
        for (int index = 0; index < nodes.Count; index++)
        {
            var node = nodes[index];
            seen.Add(node.Key);
            if (!_items.TryGetValue(node.Key, out var item))
            {
                item = new TreeViewItem
                {
                    IsExpanded = node.Kind is MtpTestNodeKind.Module or MtpTestNodeKind.Namespace or MtpTestNodeKind.Type
                                 || node.Counts.Failed > 0,
                    ContextMenu = CreateContextMenu(),
                };
                _items[node.Key] = item;
            }

            item.Tag = node;
            var signature = string.Create(CultureInfo.InvariantCulture, $"{node.Outcome}|{node.Label}|{node.Counts}|{node.Duration}");
            if (!_signatures.TryGetValue(node.Key, out var previous) || previous != signature)
            {
                _signatures[node.Key] = signature;
                item.Header = CreateHeader(node);
                AutomationProperties.SetName(item, $"{node.Label}, {OutcomeText(node.Outcome)}");
            }

            int current = target.IndexOf(item);
            if (current != index)
            {
                if (current >= 0)
                {
                    target.RemoveAt(current);
                }

                target.Insert(index, item);
            }

            Sync(item.Items, node.Children, seen);
        }

        while (target.Count > nodes.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private FrameworkElement CreateHeader(MtpTestNode node)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal, };
        header.Children.Add(CreateGlyph(node.Outcome, 13));
        header.Children.Add(new TextBlock
        {
            Text = node.Label,
            Margin = new Thickness(6, 0, 0, 0),
            FontWeight = node.Kind == MtpTestNodeKind.Module ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (node.Test is null)
        {
            header.Children.Add(Muted($"({node.Counts.Total:N0})"));
            if (node.Counts.Failed > 0)
            {
                header.Children.Add(new TextBlock
                {
                    Text = _translations.Translate("MtpRunnerFailedCount", node.Counts.Failed),
                    Foreground = _failed,
                    Margin = new Thickness(6, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }
        }

        if (node.Duration is { } duration)
        {
            header.Children.Add(Muted($"[{FormatDuration(duration)}]"));
        }

        return header;

        static TextBlock Muted(string text) => new()
        {
            Text = text,
            Opacity = 0.65,
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private ContextMenu CreateContextMenu()
    {
        var menu = new ContextMenu();
        var copyName = new MenuItem { Header = _translations.Translate("MtpRunnerCopyName"), };
        copyName.Click += (_, _) => CopySelected(node => node.FullName);
        var copyDetails = new MenuItem { Header = _translations.Translate("MtpRunnerCopyDetails"), };
        copyDetails.Click += (_, _) => CopySelected(DescribeForCopy);
        menu.Items.Add(copyName);
        menu.Items.Add(copyDetails);
        menu.Opened += (_, _) =>
        {
            if (menu.PlacementTarget is TreeViewItem item)
            {
                item.IsSelected = true;
            }
        };
        return menu;
    }

    private void CopySelected(Func<MtpTestNode, string> text)
    {
        if (Tree.SelectedItem is not TreeViewItem { Tag: MtpTestNode node, })
        {
            return;
        }

        try
        {
            Clipboard.SetText(text(node));
        }
        catch (ExternalException)
        {
            // The clipboard can be locked by another process; copying is best effort.
        }
    }

    private string DescribeForCopy(MtpTestNode node)
        => string.Join(Environment.NewLine, node.FullName, Subtitle(node), string.Empty, Describe(node)).TrimEnd();

    private void ApplyFilter()
    {
        foreach (TreeViewItem item in Tree.Items)
        {
            ApplyFilter(item, ancestorMatches: false);
        }
    }

    private bool ApplyFilter(TreeViewItem item, bool ancestorMatches)
    {
        var node = (MtpTestNode)item.Tag;
        bool matchesSearch = ancestorMatches || _search.Length == 0
                             || node.Label.Contains(_search, StringComparison.OrdinalIgnoreCase)
                             || (node.Test is not null && node.FullName.Contains(_search, StringComparison.OrdinalIgnoreCase));
        bool visible;
        if (node.Test is not null)
        {
            visible = matchesSearch && (_filter is null || Category(node.Outcome) == _filter);
        }
        else
        {
            visible = false;
            foreach (TreeViewItem child in item.Items)
            {
                visible |= ApplyFilter(child, matchesSearch && _search.Length > 0);
            }

            if (visible && (_search.Length > 0 || _filter is not null))
            {
                item.IsExpanded = true;
            }
        }

        item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        return visible;
    }

    private void SetFilter(MtpTestOutcome? outcome)
    {
        _filter = outcome;
        ApplyFilter();
    }

    private void SetExpanded(bool expanded)
    {
        foreach (var item in _items.Values)
        {
            item.IsExpanded = expanded;
        }
    }

    private void ShowView(bool tests)
    {
        _testsView.Visibility = tests ? Visibility.Visible : Visibility.Collapsed;
        Output.Visibility = tests ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Select(MtpTestNode node)
    {
        if (!_items.TryGetValue(node.Key, out var item))
        {
            return;
        }

        for (var parent = item.Parent as TreeViewItem; parent is not null; parent = parent.Parent as TreeViewItem)
        {
            parent.IsExpanded = true;
        }

        item.IsSelected = true;
        item.BringIntoView();
    }

    private void RenderDetails()
    {
        if (Tree.SelectedItem is not TreeViewItem { Tag: MtpTestNode node, })
        {
            DetailsTitle.Text = string.Empty;
            _detailsSubtitle.ClearValue(TextBlock.ForegroundProperty);
            _detailsSubtitle.Text = _translations.Translate(_roots.Count == 0 ? "MtpRunnerWaitingDetails" : "MtpRunnerSelectTest");
            SetText(Details, string.Empty);
            return;
        }

        DetailsTitle.Text = node.FullName;
        _detailsSubtitle.Text = Subtitle(node);
        if (node.Outcome == MtpTestOutcome.Failed)
        {
            _detailsSubtitle.Foreground = _failed;
        }
        else
        {
            _detailsSubtitle.ClearValue(TextBlock.ForegroundProperty);
        }

        SetText(Details, Describe(node));
    }

    private string Subtitle(MtpTestNode node)
    {
        var parts = new List<string> { OutcomeText(node.Outcome), };
        if (node.Duration is { } duration)
        {
            parts.Add(FormatDuration(duration));
        }

        if (node.Test?.Module is { } module)
        {
            parts.Add(module);
        }

        return string.Join("  ·  ", parts);
    }

    private string Describe(MtpTestNode node)
    {
        var text = new StringBuilder();
        if (node.Test is { } test)
        {
            bool structured = test.Message is not null || test.StackTrace is not null || test.Output is not null;
            AppendSection(text, _translations.Translate("MtpRunnerMessage"), test.Message);
            AppendSection(text, _translations.Translate("MtpRunnerStackTrace"), test.StackTrace);
            AppendSection(text, _translations.Translate("MtpRunnerOutputTab"), test.Output);
            if (!structured)
            {
                AppendSection(text, null, test.Details);
            }

            return text.Length == 0 ? _translations.Translate("MtpRunnerNoDetails") : text.ToString().TrimEnd();
        }

        var counts = node.Counts;
        text.AppendLine(_translations.Translate("MtpSummaryPassed", counts.Passed));
        text.AppendLine(_translations.Translate("MtpSummaryFailed", counts.Failed));
        text.AppendLine(_translations.Translate("MtpSummarySkipped", counts.Skipped));
        if (counts.Running + counts.Pending > 0)
        {
            text.AppendLine(_translations.Translate("MtpRunnerFilterRunning", counts.Running + counts.Pending));
        }

        var failures = node.Tests().Where(child => child.Outcome == MtpTestOutcome.Failed).ToArray();
        if (failures.Length > 0)
        {
            text.AppendLine().AppendLine(_translations.Translate("MtpRunnerFailedTests"));
            foreach (var failure in failures)
            {
                text.Append("  ").AppendLine(failure.FullName);
                var message = failure.Test!.Message ?? failure.Test.Details;
                if (!string.IsNullOrWhiteSpace(message))
                {
                    text.Append("    ").AppendLine(message.ReplaceLineEndings(Environment.NewLine + "    ").TrimEnd());
                }
            }
        }

        return text.ToString().TrimEnd();
    }

    private static void AppendSection(StringBuilder text, string? title, string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        if (title is not null)
        {
            text.AppendLine(title);
        }

        text.AppendLine(content.TrimEnd()).AppendLine();
    }

    private string OutcomeText(MtpTestOutcome outcome) => _translations.Translate("MtpOutcome" + outcome);

    private static MtpTestOutcome Category(MtpTestOutcome outcome)
        => outcome == MtpTestOutcome.Pending ? MtpTestOutcome.Running : outcome;

    private static MtpTestNode? FirstFailure(IEnumerable<MtpTestNode> nodes)
        => nodes.SelectMany(node => node.Tests()).FirstOrDefault(node => node.Outcome == MtpTestOutcome.Failed);

    internal static string FormatDuration(TimeSpan duration) => duration switch
    {
        { TotalSeconds: < 1, } => string.Create(CultureInfo.CurrentCulture, $"{Math.Round(duration.TotalMilliseconds):N0} ms"),
        { TotalMinutes: < 1, } => string.Create(CultureInfo.CurrentCulture, $"{duration.TotalSeconds:N2} s"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{(int)duration.TotalMinutes} m {duration.Seconds} s"),
    };

    private static Window CreateWindow(string actionName, ProcessVisualizationOptions options)
    {
        var mainWindow = Application.Current.MainWindow;
        var workArea = SystemParameters.WorkArea;
        var window = new Window
        {
            Title = actionName,
            Width = Math.Min(1000, workArea.Width),
            Height = Math.Min(640, workArea.Height),
            MinWidth = 480,
            MinHeight = 300,
            ShowActivated = false,
            Opacity = options.Opacity,
            Background = mainWindow?.TryFindResource("PreviewBackground") as Brush ?? SystemColors.WindowBrush,
            Foreground = mainWindow?.TryFindResource("PreviewForeground") as Brush ?? SystemColors.WindowTextBrush,
            WindowStartupLocation = WindowStartupLocation.Manual,
        };
        window.Left = workArea.Right - window.Width - 12;
        window.Top = workArea.Bottom - window.Height - 12;
        return window;
    }

    private static FrameworkElement CreateText(bool selectable, Window window)
    {
        if (selectable)
        {
            return new TextBox
            {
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
            Content = new TextBlock { FontFamily = new FontFamily("Consolas"), },
        };
    }

    private static void SetText(FrameworkElement view, string text)
    {
        switch (view)
        {
            case TextBox box:
                box.Text = text;
                break;
            case ScrollViewer { Content: TextBlock block, }:
                block.Text = text;
                break;
        }
    }

    private FrameworkElement CreateSearchBox(string hint)
    {
        var box = new TextBox
        {
            Width = 200,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Window.Background,
            Foreground = Window.Foreground,
        };
        AutomationProperties.SetName(box, hint);
        var placeholder = new TextBlock
        {
            Text = hint,
            Opacity = 0.55,
            Margin = new Thickness(5, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        box.TextChanged += (_, _) =>
        {
            placeholder.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Search(box.Text);
        };
        var host = new Grid { Margin = new Thickness(8, 0, 8, 0), };
        host.Children.Add(box);
        host.Children.Add(placeholder);
        return host;
    }

    private RadioButton CreateToggle(object content)
    {
        var button = new RadioButton { Content = content, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 2, 0), Foreground = Window.Foreground, };
        button.SetResourceReference(FrameworkElement.StyleProperty, ToolBar.RadioButtonStyleKey);
        return button;
    }

    private Button CreateButton(string text, Action action)
    {
        var button = new Button { Content = text, Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(2, 0, 0, 0), Foreground = Window.Foreground, };
        button.SetResourceReference(FrameworkElement.StyleProperty, ToolBar.ButtonStyleKey);
        button.Click += (_, _) => action();
        return button;
    }

    private static Border CreateGlyph(MtpTestOutcome outcome, double size)
    {
        var glyph = new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                FontSize = size * 0.65,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        UpdateGlyph(glyph, outcome);
        return glyph;
    }

    private static void UpdateGlyph(Border glyph, MtpTestOutcome outcome)
    {
        var (brush, symbol) = outcome switch
        {
            MtpTestOutcome.Passed => (_passed, "\u2713"),
            MtpTestOutcome.Failed => (_failed, "\u2715"),
            MtpTestOutcome.Skipped => (_skipped, "\u2013"),
            MtpTestOutcome.Running => (_running, "\u25B6"),
            _ => (null, string.Empty),
        };
        glyph.Background = brush ?? Brushes.Transparent;
        glyph.BorderBrush = _skipped;
        glyph.BorderThickness = new Thickness(brush is null ? 1.5 : 0);
        ((TextBlock)glyph.Child).Text = symbol;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
