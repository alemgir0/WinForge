using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WinForge.App.Presentation;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.ViewModels;

/// <summary>
/// ViewModel managing read-only printer inventory state, default printer changes, and refresh operations.
/// </summary>
public sealed class PrintersViewModel : ObservableObject
{
    private readonly PrinterInventoryService _inventoryService;
    private readonly DefaultPrinterRemediationService? _defaultPrinterService;
    private readonly PrinterRemovalService? _removalService;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private bool _isLoading;
    private bool _isMutatingDefault;
    private bool _isRemoving;
    private bool _isRemovalConfirmationVisible;
    private PrinterRemovalPlan? _pendingRemovalPlan;
    private string? _errorMessage;
    private string? _notificationMessage;
    private bool _canRollbackDefault;
    private string? _rollbackPrinterName;
    private DefaultPrinterRemediationBackup? _lastBackup;
    private int _printerCount;

    public PrintersViewModel(
        PrinterInventoryService inventoryService,
        DefaultPrinterRemediationService? defaultPrinterService = null,
        PrinterRemovalService? removalService = null)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _defaultPrinterService = defaultPrinterService;
        _removalService = removalService;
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

        SetDefaultCommand = new RelayCommand(async param => await SetDefaultAsync(param));
        RollbackDefaultCommand = new RelayCommand(async _ => await RollbackDefaultAsync());
        DismissNotificationCommand = new RelayCommand(_ => DismissNotification());
        RequestRemovePrinterCommand = new RelayCommand(async param => await RequestRemovePrinterAsync(param));
        ConfirmRemovePrinterCommand = new RelayCommand(async _ => await ConfirmRemovePrinterAsync());
        CancelRemovePrinterCommand = new RelayCommand(_ => CancelRemovePrinter());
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

    public bool IsMutatingDefault
    {
        get => _isMutatingDefault;
        private set => SetField(ref _isMutatingDefault, value);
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

    public string? NotificationMessage
    {
        get => _notificationMessage;
        private set
        {
            if (SetField(ref _notificationMessage, value))
            {
                OnPropertyChanged(nameof(HasNotification));
            }
        }
    }

    public bool HasNotification => !string.IsNullOrWhiteSpace(NotificationMessage);

    public bool CanRollbackDefault
    {
        get => _canRollbackDefault;
        private set => SetField(ref _canRollbackDefault, value);
    }

    public string? RollbackPrinterName
    {
        get => _rollbackPrinterName;
        private set => SetField(ref _rollbackPrinterName, value);
    }

    public bool IsRemoving
    {
        get => _isRemoving;
        private set => SetField(ref _isRemoving, value);
    }

    public bool IsRemovalConfirmationVisible
    {
        get => _isRemovalConfirmationVisible;
        private set => SetField(ref _isRemovalConfirmationVisible, value);
    }

    public PrinterRemovalPlan? PendingRemovalPlan
    {
        get => _pendingRemovalPlan;
        private set
        {
            if (SetField(ref _pendingRemovalPlan, value))
            {
                OnPropertyChanged(nameof(HasPendingRemovalPlan));
            }
        }
    }

    public bool HasPendingRemovalPlan => PendingRemovalPlan != null;

    public bool HasPrinters => Printers.Count > 0;

    public bool IsEmpty => !IsLoading && !HasError && Printers.Count == 0;

    public AsyncRelayCommand RefreshCommand { get; }

    public ICommand OpenDetailsCommand { get; }

    public ICommand SetDefaultCommand { get; }

    public ICommand RollbackDefaultCommand { get; }

    public ICommand DismissNotificationCommand { get; }

    public ICommand RequestRemovePrinterCommand { get; }

    public ICommand ConfirmRemovePrinterCommand { get; }

    public ICommand CancelRemovePrinterCommand { get; }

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

    public async Task SetDefaultAsync(object? param, CancellationToken cancellationToken = default)
    {
        string? printerName = param switch
        {
            PrinterItemViewModel item => item.Name,
            string name => name,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(printerName) || _defaultPrinterService == null)
        {
            return;
        }

        // Invalidate previous stale backup
        _lastBackup = null;
        UpdateUi(() =>
        {
            CanRollbackDefault = false;
            RollbackPrinterName = null;
            IsMutatingDefault = true;
            ErrorMessage = null;
        });

        try
        {
            var plan = await _defaultPrinterService.AnalyzeSetDefaultAsync(printerName, cancellationToken).ConfigureAwait(false);
            if (!plan.CanApply)
            {
                UpdateUi(() =>
                {
                    NotificationMessage = plan.Assessment;
                });
                return;
            }

            var result = await _defaultPrinterService.ApplySetDefaultFixAsync(printerName, plan, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                _lastBackup = result.Backup;
                UpdateUi(() =>
                {
                    NotificationMessage = $"Default printer changed to '{printerName}'.";
                    CanRollbackDefault = result.CanRollback;
                    RollbackPrinterName = result.PreviousDefaultPrinterName;
                });

                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateUi(() =>
                {
                    ErrorMessage = result.Message;
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Canceled cleanly
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ErrorMessage = $"Failed to set default printer: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsMutatingDefault = false;
            });
        }
    }

    public async Task RollbackDefaultAsync(CancellationToken cancellationToken = default)
    {
        if (_defaultPrinterService == null || _lastBackup == null)
        {
            return;
        }

        var backupToRestore = _lastBackup;
        UpdateUi(() =>
        {
            IsMutatingDefault = true;
            ErrorMessage = null;
        });

        try
        {
            var result = await _defaultPrinterService.RollbackSetDefaultFixAsync(backupToRestore.TargetPrinterName, backupToRestore, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                _lastBackup = null;
                UpdateUi(() =>
                {
                    CanRollbackDefault = false;
                    RollbackPrinterName = null;
                    NotificationMessage = $"Default printer restored to '{result.RestoredPrinterName}'.";
                });

                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateUi(() =>
                {
                    ErrorMessage = result.Message;
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Canceled cleanly
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ErrorMessage = $"Failed to restore default printer: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsMutatingDefault = false;
            });
        }
    }

    public async Task RequestRemovePrinterAsync(object? param, CancellationToken cancellationToken = default)
    {
        string? printerName = param switch
        {
            PrinterItemViewModel item => item.Name,
            string name => name,
            _ => null
        };

        if (string.IsNullOrWhiteSpace(printerName) || _removalService == null)
        {
            return;
        }

        UpdateUi(() =>
        {
            IsRemoving = true;
            ErrorMessage = null;
        });

        try
        {
            var plan = await _removalService.AnalyzePrinterRemovalAsync(printerName, cancellationToken).ConfigureAwait(false);
            if (!plan.CanApply)
            {
                UpdateUi(() =>
                {
                    ErrorMessage = plan.Assessment;
                    PendingRemovalPlan = null;
                    IsRemovalConfirmationVisible = false;
                });
                return;
            }

            UpdateUi(() =>
            {
                PendingRemovalPlan = plan;
                IsRemovalConfirmationVisible = true;
            });
        }
        catch (OperationCanceledException)
        {
            // Canceled cleanly
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                ErrorMessage = $"Failed to analyze printer removal: {ex.Message}";
                PendingRemovalPlan = null;
                IsRemovalConfirmationVisible = false;
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsRemoving = false;
            });
        }
    }

    public async Task ConfirmRemovePrinterAsync(CancellationToken cancellationToken = default)
    {
        if (_removalService == null || PendingRemovalPlan == null)
        {
            return;
        }

        var plan = PendingRemovalPlan;

        UpdateUi(() =>
        {
            IsRemovalConfirmationVisible = false;
            IsRemoving = true;
            ErrorMessage = null;
        });

        try
        {
            var result = await _removalService.ApplyPrinterRemovalAsync(plan.PrinterName, plan, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                UpdateUi(() =>
                {
                    PendingRemovalPlan = null;
                    NotificationMessage = $"Printer queue '{plan.PrinterName}' was successfully removed.";
                    CanRollbackDefault = false;
                    RollbackPrinterName = null;
                    _lastBackup = null;
                });

                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateUi(() =>
                {
                    PendingRemovalPlan = null;
                    ErrorMessage = result.Message;
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Canceled cleanly
        }
        catch (Exception ex)
        {
            UpdateUi(() =>
            {
                PendingRemovalPlan = null;
                ErrorMessage = $"Failed to remove printer queue: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsRemoving = false;
            });
        }
    }

    public void CancelRemovePrinter()
    {
        PendingRemovalPlan = null;
        IsRemovalConfirmationVisible = false;
    }

    public void DismissNotification()
    {
        NotificationMessage = null;
        CanRollbackDefault = false;
        RollbackPrinterName = null;
        _lastBackup = null;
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
