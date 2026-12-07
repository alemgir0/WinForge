using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class WindowsView : UserControl
{
    public WindowsView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is WindowsViewModel vm && !vm.HasCollected && !vm.IsLoading)
            await vm.RefreshAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is WindowsViewModel vm)
            vm.CancelReadOnlyOperations();
    }
}
