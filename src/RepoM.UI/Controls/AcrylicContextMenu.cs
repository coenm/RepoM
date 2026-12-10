namespace RepoM.UI.Controls;

using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoM.UI.Services;

public class AcrylicContextMenu : ContextMenu
{
    public bool UseFlatPopupStyle { get; set; }

    protected override void OnOpened(RoutedEventArgs e)
    {
        base.OnOpened(e);

        AcrylicHelper.EnableBlur(this);

        if (UseFlatPopupStyle)
        {
            Dispatcher.BeginInvoke((Action)(() =>
            {
                UpdateLayout();
                if (ItemContainerGenerator.ContainerFromIndex(0) is DependencyObject firstItem
                    && VisualTreeHelper.GetParent(firstItem) is Visual itemsHost)
                {
                    ApplyFlatPopupStyle(itemsHost);
                }
            }));
        }
    }

    internal void ApplyFlatPopupStyle(Visual itemsHost)
    {
        DependencyObject? parent = itemsHost;
        var hasSurface = false;
        while (parent != null)
        {
            // Theme shadow margins become a black strip around a native acrylic popup.
            if (parent is FrameworkElement element)
            {
                element.Margin = new Thickness(0);
                element.Effect = null;
            }

            if (parent is Border border)
            {
                if (hasSurface)
                {
                    ApplyTransparentBorderStyle(border);
                }
                else
                {
                    ApplySurfaceBorderStyle(border);
                }

                hasSurface = true;
            }

            parent = VisualTreeHelper.GetParent(parent);
        }
    }

    private void ApplySurfaceBorderStyle(Border border)
    {
        border.Background = Background;
        border.BorderBrush = BorderBrush;
        border.BorderThickness = BorderThickness;
        border.Padding = new Thickness(0, 4, 0, 4);
        border.CornerRadius = new CornerRadius(2);
    }

    private static void ApplyTransparentBorderStyle(Border border)
    {
        border.Background = Brushes.Transparent;
        border.BorderBrush = Brushes.Transparent;
        border.BorderThickness = new Thickness(0);
        border.Padding = new Thickness(0);
        border.CornerRadius = new CornerRadius(2);
    }
}