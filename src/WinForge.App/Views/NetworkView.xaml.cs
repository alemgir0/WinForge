using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class NetworkView : UserControl
{
    public NetworkView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is NetworkViewModel vm && !vm.HasCollected && !vm.IsLoading)
            await vm.RefreshAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is NetworkViewModel vm)
            vm.CancelReadOnlyOperations();
    }
}
