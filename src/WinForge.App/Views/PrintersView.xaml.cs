using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

/// <summary>
/// Interaction logic for PrintersView.xaml
/// </summary>
public partial class PrintersView : UserControl
{
    public PrintersView()
    {
        InitializeComponent();
    }

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is PrintersViewModel vm && vm.Printers.Count == 0 && !vm.IsLoading && !vm.HasError)
        {
            await vm.RefreshAsync();
        }
    }
}
