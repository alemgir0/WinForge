using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class LogsView : UserControl
{
    public LogsView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is LogsViewModel vm && !vm.HasQueried && !vm.IsLoading)
            await vm.LoadAsync();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is LogsViewModel vm)
            vm.CancelReadOnlyOperations();
    }
}
