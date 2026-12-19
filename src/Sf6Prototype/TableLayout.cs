using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Sf6Prototype;

internal static class TableLayout
{
    // Follow the actual row viewport, including theme insets and scrollbars that come and go.
    public static void AlignHeader(Border host, FrameworkElement list)
    {
        var header = (FrameworkElement)host.Child;
        void Update()
        {
            var viewer = FindViewer(list);
            if (viewer?.Template?.FindName("PART_ScrollContentPresenter", viewer) is not ScrollContentPresenter viewport ||
                viewport.ActualWidth <= 0 || host.ActualWidth <= 0) return;
            var left = viewport.TranslatePoint(new Point(), host).X;
            var right = viewport.TranslatePoint(new Point(viewport.ActualWidth, 0), host).X;
            var margin = new Thickness(Math.Max(0, left), 0, Math.Max(0, host.ActualWidth - right), 0);
            if (Math.Abs(header.Margin.Left - margin.Left) > .01 || Math.Abs(header.Margin.Right - margin.Right) > .01)
                header.Margin = margin;
        }

        list.Loaded += (_, _) => Update();
        list.SizeChanged += (_, _) => Update();
        host.SizeChanged += (_, _) => Update();
        list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            if (e.ViewportWidthChange != 0 || e.ExtentWidthChange != 0) Update();
        }));
    }

    public static ScrollViewer? FindViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer viewer) return viewer;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindViewer(VisualTreeHelper.GetChild(parent, i)) is { } child) return child;
        return null;
    }
}
