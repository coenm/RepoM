namespace RepoM.Plugin.DotNetTestResults;

using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using RepoM.Api.Common;

internal static class MtpResultHeader
{
    public static FrameworkElement Create(MtpTestSummary? summary, ITranslationService translations, IReadOnlyList<MtpTestResult> tests, bool selectable)
    {
        var panel = CreateSummary(summary, translations);
        if (tests.Count > 0)
        {
            var list = new ListBox
            {
                MaxHeight = 105,
                ItemsSource = tests.Select(test => $"{test.State}  |  {test.Name}").ToArray(),
            };
            var details = new TextBlock { TextWrapping = TextWrapping.Wrap, };
            FrameworkElement detailView;
            if (selectable)
            {
                detailView = new TextBox
                {
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                };
            }
            else
            {
                detailView = new ScrollViewer { Content = details, };
            }

            detailView.MaxHeight = 50;
            detailView.Visibility = Visibility.Collapsed;
            list.SelectionChanged += (_, _) =>
            {
                var selected = list.SelectedIndex >= 0 ? tests[list.SelectedIndex].Details : null;
                if (detailView is TextBox copyable)
                {
                    copyable.Text = selected ?? string.Empty;
                }
                else
                {
                    details.Text = selected ?? string.Empty;
                }
                detailView.Visibility = string.IsNullOrWhiteSpace(selected) ? Visibility.Collapsed : Visibility.Visible;
            };
            var body = new StackPanel();
            body.Children.Add(list);
            body.Children.Add(detailView);
            panel.Children.Add(new Expander
            {
                Header = translations.Translate("MtpTestDetails", tests.Count),
                Content = body,
                Margin = new Thickness(0, 4, 0, 0),
            });
        }

        return panel;
    }

    private static StackPanel CreateSummary(MtpTestSummary? summary, ITranslationService translations)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12), };
        if (summary is null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = translations.Translate("MtpSummaryUnavailable"),
                TextWrapping = TextWrapping.Wrap,
            });
            return panel;
        }

        var title = translations.Translate("MtpSummaryTitle", summary.Total, summary.Duration);
        if (summary.RunErrors > 0)
        {
            title += "  |  " + translations.Translate("MtpSummaryRunErrors", summary.RunErrors);
        }

        panel.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, });
        var outcomes = new[]
        {
            (Count: summary.Passed, Label: translations.Translate("MtpSummaryPassed", summary.Passed), Color: Color.FromRgb(46, 160, 67)),
            (Count: summary.Failed, Label: translations.Translate("MtpSummaryFailed", summary.Failed), Color: Color.FromRgb(218, 54, 51)),
            (Count: summary.Skipped, Label: translations.Translate("MtpSummarySkipped", summary.Skipped), Color: Color.FromRgb(128, 135, 143)),
        };

        if (summary.Total > 0)
        {
            var bar = new Grid { Height = 12, Margin = new Thickness(0, 8, 0, 6), };
            AutomationProperties.SetName(bar, string.Join(", ", outcomes.Select(outcome => outcome.Label)));
            var visible = outcomes.Where(outcome => outcome.Count > 0).ToArray();
            for (int index = 0; index < visible.Length; index++)
            {
                var (count, label, color) = visible[index];
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star), });
                double left = index == 0 ? 4 : 0;
                double right = index == visible.Length - 1 ? 4 : 0;
                var segment = new Border
                {
                    Background = new SolidColorBrush(color),
                    CornerRadius = new CornerRadius(left, right, right, left),
                    ToolTip = label,
                };
                Grid.SetColumn(segment, index);
                bar.Children.Add(segment);
            }

            panel.Children.Add(bar);
        }

        var legend = new WrapPanel { Margin = new Thickness(0, 3, 0, 0), };
        foreach (var (_, label, color) in outcomes)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 0), };
            item.Children.Add(new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(color),
                Margin = new Thickness(0, 0, 5, 0),
            });
            item.Children.Add(new TextBlock { Text = label, });
            legend.Children.Add(item);
        }

        panel.Children.Add(legend);
        return panel;
    }
}
