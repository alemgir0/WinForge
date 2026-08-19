using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WinForge.App.Presentation;
using WinForge.Modules.Printers;

namespace WinForge.App.ViewModels;

/// <summary>
/// ViewModel managing read-only printer inventory state and refresh operations.
/// </summary>
public sealed class PrintersViewModel : ObservableObject
{
    private readonly PrinterInventoryService _inventoryService;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private bool _isLoading;
    private string? _errorMessage;
    private int _printerCount;

    public PrintersViewModel(PrinterInventoryService inventoryService)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        Printers = new ObservableCollection<PrinterItemViewModel>();
        RefreshCommand = new AsyncRelayCommand(() => RefreshAsync());
        OpenDetailsCommand = new RelayCommand(param =>
        {
            string? printerName = param switch
            {
                PrinterItemViewModel item => item.Name,
                string name => name,
                _ => null
            };

            if (!string.IsNullOrWhiteSpace(printerName))
            {
                RequestOpenDetails?.Invoke(printerName);
            }
        });
    }

    public event Action<string>? RequestOpenDetails;

    public ObservableCollection<PrinterItemViewModel> Printers { get; }

    public int PrinterCount
    {
        get => _printerCount;
        private set => SetField(ref _printerCount, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetField(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (SetField(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public bool HasPrinters => Printers.Count > 0;

    public bool IsEmpty => !IsLoading && !HasError && Printers.Count == 0;

    public AsyncRelayCommand RefreshCommand { get; }

    public ICommand OpenDetailsCommand { get; }

    /// <summary>
    /// Refreshes the printer queue inventory asynchronously without blocking the UI.
    /// </summary>
    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (!await _refreshLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            // Another refresh is already running
            return;
        }

        try
        {
            UpdateUi(() =>
            {
                IsLoading = true;
                ErrorMessage = null;
            });

            var rawPrinters = await _inventoryService.GetPrintersAsync(cancellationToken).ConfigureAwait(false);

            var viewModels = rawPrinters.Select(p => new PrinterItemViewModel(p)).ToList();

            UpdateUi(() =>
            {
                Printers.Clear();
                foreach (var vm in viewModels)
                {
                    Printers.Add(vm);
                }

                PrinterCount = Printers.Count;
                OnPropertyChanged(nameof(HasPrinters));
                OnPropertyChanged(nameof(IsEmpty));
            });
        }
        catch (OperationCanceledException)
        {
            // Operation canceled cleanly
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ErrorMessage = $"Failed to retrieve printer queues: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsLoading = false;
            });
            _refreshLock.Release();
        }
    }

    private static void UpdateUi(Action action)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(action);
        }
        else
        {
            action();
        }
    }
}
