using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class SystemView : UserControl
{
    public SystemView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SystemViewModel vm && !vm.HasCollected && !vm.IsLoading)
            await vm.RefreshAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is SystemViewModel vm)
            vm.CancelReadOnlyOperations();
    }
}
