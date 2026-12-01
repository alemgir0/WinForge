using System.Windows;
using System.Windows.Controls;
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
}
