using System.Windows;
using System.Windows.Controls;
using WinForge.App.ViewModels;

namespace WinForge.App.Views;

/// <summary>
/// Interaction logic for PrinterDetailsView.xaml.
/// </summary>
public partial class PrinterDetailsView : UserControl
{
    public PrinterDetailsView()
    {
        InitializeComponent();
    }

    private async void OnViewLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is PrinterDetailsViewModel vm && vm.Snapshot == null && !vm.IsLoading && !vm.HasError)
        {
            await vm.LoadDetailsAsync();
        }
    }
}
