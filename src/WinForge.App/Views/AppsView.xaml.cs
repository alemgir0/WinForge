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

    private void OnNestedDataGridPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0 || sender is not DependencyObject source)
            return;

        var innerScrollViewer = FindDescendantScrollViewer(source);
        bool canScrollInner = innerScrollViewer is not null &&
                              innerScrollViewer.ScrollableHeight > 0 &&
                              ((e.Delta > 0 && innerScrollViewer.VerticalOffset > 0) ||
                               (e.Delta < 0 && innerScrollViewer.VerticalOffset < innerScrollViewer.ScrollableHeight));

        if (canScrollInner)
            return;

        var ancestorScrollViewer = FindAncestorScrollViewer(source);
        if (ancestorScrollViewer is not null && ancestorScrollViewer.ScrollableHeight > 0)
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

    private static ScrollViewer? FindAncestorScrollViewer(DependencyObject start)
    {
        DependencyObject? current = VisualTreeHelper.GetParent(start);
        while (current is not null)
        {
            if (current is ScrollViewer sv)
                return sv;

            current = VisualTreeHelper.GetParent(current);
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
