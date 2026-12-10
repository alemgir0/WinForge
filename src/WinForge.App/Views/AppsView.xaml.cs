using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class AppsView : UserControl
{
    public AppsView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppsViewModel vm && !vm.HasCollected && !vm.IsLoading) await vm.RefreshAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppsViewModel vm)
        {
            vm.CancelRefresh();
            vm.CancelExport();
            vm.CancelImport();
            vm.Catalog?.Cancel();
            vm.PackageBuilder.Cancel();
        }
    }

    private const double ScrollEpsilon = 1e-3;

    private void OnNestedDataGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || sender is not DependencyObject source)
            return;

        if (source is ScrollViewer &&
            e.OriginalSource is DependencyObject originalSource &&
            HasCloserNestedScrollViewer(originalSource, source))
        {
            return;
        }

        var innerScrollViewer = source as ScrollViewer ?? FindDescendantScrollViewer(source);
        bool canScrollInner = innerScrollViewer is not null &&
                              CanScrollInDirection(innerScrollViewer, e.Delta);

        if (canScrollInner)
            return;

        var ancestorScrollViewer = FindScrollableAncestorScrollViewer(source, e.Delta);
        if (ancestorScrollViewer is not null)
        {
            e.Handled = true;
            var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
            {
                RoutedEvent = UIElement.MouseWheelEvent,
                Source = sender
            };
            ancestorScrollViewer.RaiseEvent(forwarded);
        }
    }

    private static bool CanScrollInDirection(ScrollViewer scrollViewer, int delta)
    {
        if (scrollViewer.ScrollableHeight <= ScrollEpsilon)
            return false;

        return (delta > 0 && scrollViewer.VerticalOffset > ScrollEpsilon) ||
               (delta < 0 && scrollViewer.VerticalOffset < scrollViewer.ScrollableHeight - ScrollEpsilon);
    }

    private static bool HasCloserNestedScrollViewer(DependencyObject originalSource, DependencyObject boundary)
    {
        if (ReferenceEquals(originalSource, boundary))
            return false;

        bool sawNestedScrollViewer = false;
        DependencyObject? current = originalSource;
        while (current is not null)
        {
            if (ReferenceEquals(current, boundary))
                return sawNestedScrollViewer;

            if (current is ScrollViewer)
                sawNestedScrollViewer = true;

            current = GetParentObject(current);
        }

        return false;
    }

    private static DependencyObject? GetParentObject(DependencyObject child)
    {
        if (child is ContentElement contentElement)
            return ContentOperations.GetParent(contentElement) ?? LogicalTreeHelper.GetParent(contentElement);

        if (child is Visual or System.Windows.Media.Media3D.Visual3D)
            return VisualTreeHelper.GetParent(child) ?? LogicalTreeHelper.GetParent(child);

        return LogicalTreeHelper.GetParent(child);
    }

    private static ScrollViewer? FindScrollableAncestorScrollViewer(DependencyObject start, int delta)
    {
        DependencyObject? current = GetParentObject(start);
        while (current is not null)
        {
            if (current is ScrollViewer sv && CanScrollInDirection(sv, delta))
                return sv;

            current = GetParentObject(current);
        }

        return null;
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv)
                return sv;

            ScrollViewer? nested = FindDescendantScrollViewer(child);
            if (nested is not null)
                return nested;
        }

        return null;
    }
}
