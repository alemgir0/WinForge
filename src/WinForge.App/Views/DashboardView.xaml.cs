using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView() => InitializeComponent();

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not DashboardViewModel vm)
            return;

        if (!vm.HasLoadedOnce && !vm.IsLoading)
            await vm.RefreshAllAsync();
        else
            vm.EvaluateStaleness();
    }

    private void OnViewUnloaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is DashboardViewModel vm)
            vm.CancelReadOnlyOperations();
    }
}
