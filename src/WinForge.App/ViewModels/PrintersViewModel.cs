using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using WinForge.App.Presentation;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.ViewModels;

/// <summary>
/// ViewModel managing read-only printer inventory state, default printer changes, printer queue creation, and removal operations.
/// </summary>
public sealed class PrintersViewModel : ObservableObject
{
    private readonly PrinterInventoryService _inventoryService;
    private readonly DefaultPrinterRemediationService? _defaultPrinterService;
    private readonly PrinterRemovalService? _removalService;
    private readonly PrinterQueueCreationService? _creationService;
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

    // Add Printer state
    private bool _isAddPrinterModalVisible;
    private bool _isAddPrinterConfirming;
    private bool _isLoadingAddPrinterSources;
    private bool _isAnalyzingAddPrinter;
    private bool _isCreatingPrinter;
    private string _addPrinterQueueName = string.Empty;
    private InstalledDriverInfo? _selectedDriver;
    private ExistingPortInfo? _selectedPort;
    private PrinterQueueCreationPlan? _pendingCreationPlan;
    private string? _addPrinterErrorMessage;

    public PrintersViewModel(
        PrinterInventoryService inventoryService,
        DefaultPrinterRemediationService? defaultPrinterService = null,
        PrinterRemovalService? removalService = null,
        PrinterQueueCreationService? creationService = null)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _defaultPrinterService = defaultPrinterService;
        _removalService = removalService;
        _creationService = creationService;

        Printers = new ObservableCollection<PrinterItemViewModel>();
        AvailableDrivers = new ObservableCollection<InstalledDriverInfo>();
        AvailablePorts = new ObservableCollection<ExistingPortInfo>();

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

        // Add Printer commands
        OpenAddPrinterCommand = new RelayCommand(async _ => await OpenAddPrinterAsync());
        RefreshAddPrinterSourcesCommand = new RelayCommand(async _ => await RefreshAddPrinterSourcesAsync());
        AnalyzeAddPrinterCommand = new RelayCommand(async _ => await AnalyzeAddPrinterAsync());
        BackToAddPrinterInputsCommand = new RelayCommand(_ => BackToAddPrinterInputs());
        ConfirmCreatePrinterCommand = new RelayCommand(async _ => await ConfirmCreatePrinterAsync());
        CancelAddPrinterCommand = new RelayCommand(_ => CancelAddPrinter());
    }

    public event Action<string>? RequestOpenDetails;

    public ObservableCollection<PrinterItemViewModel> Printers { get; }
    public ObservableCollection<InstalledDriverInfo> AvailableDrivers { get; }
    public ObservableCollection<ExistingPortInfo> AvailablePorts { get; }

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

    // Add Printer properties
    public bool IsAddPrinterModalVisible
    {
        get => _isAddPrinterModalVisible;
        private set => SetField(ref _isAddPrinterModalVisible, value);
    }

    public bool IsAddPrinterConfirming
    {
        get => _isAddPrinterConfirming;
        private set => SetField(ref _isAddPrinterConfirming, value);
    }

    public bool IsLoadingAddPrinterSources
    {
        get => _isLoadingAddPrinterSources;
        private set => SetField(ref _isLoadingAddPrinterSources, value);
    }

    public bool IsAnalyzingAddPrinter
    {
        get => _isAnalyzingAddPrinter;
        private set => SetField(ref _isAnalyzingAddPrinter, value);
    }

    public bool IsCreatingPrinter
    {
        get => _isCreatingPrinter;
        private set => SetField(ref _isCreatingPrinter, value);
    }

    public string AddPrinterQueueName
    {
        get => _addPrinterQueueName;
        set
        {
            if (SetField(ref _addPrinterQueueName, value))
            {
                OnPropertyChanged(nameof(CanAnalyzeAddPrinter));
            }
        }
    }

    public InstalledDriverInfo? SelectedDriver
    {
        get => _selectedDriver;
        set
        {
            if (SetField(ref _selectedDriver, value))
            {
                OnPropertyChanged(nameof(CanAnalyzeAddPrinter));
            }
        }
    }

    public ExistingPortInfo? SelectedPort
    {
        get => _selectedPort;
        set
        {
            if (SetField(ref _selectedPort, value))
            {
                OnPropertyChanged(nameof(CanAnalyzeAddPrinter));
            }
        }
    }

    public PrinterQueueCreationPlan? PendingCreationPlan
    {
        get => _pendingCreationPlan;
        private set
        {
            if (SetField(ref _pendingCreationPlan, value))
            {
                OnPropertyChanged(nameof(HasPendingCreationPlan));
            }
        }
    }

    public bool HasPendingCreationPlan => PendingCreationPlan != null;

    public string? AddPrinterErrorMessage
    {
        get => _addPrinterErrorMessage;
        private set
        {
            if (SetField(ref _addPrinterErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasAddPrinterError));
            }
        }
    }

    public bool HasAddPrinterError => !string.IsNullOrWhiteSpace(AddPrinterErrorMessage);

    public bool CanAnalyzeAddPrinter =>
        !string.IsNullOrWhiteSpace(AddPrinterQueueName) &&
        SelectedDriver != null &&
        SelectedPort != null &&
        !IsAnalyzingAddPrinter &&
        !IsCreatingPrinter;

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

    // Add Printer commands
    public ICommand OpenAddPrinterCommand { get; }
    public ICommand RefreshAddPrinterSourcesCommand { get; }
    public ICommand AnalyzeAddPrinterCommand { get; }
    public ICommand BackToAddPrinterInputsCommand { get; }
    public ICommand ConfirmCreatePrinterCommand { get; }
    public ICommand CancelAddPrinterCommand { get; }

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

    // Add Printer methods
    public async Task OpenAddPrinterAsync(CancellationToken cancellationToken = default)
    {
        UpdateUi(() =>
        {
            AddPrinterQueueName = string.Empty;
            SelectedDriver = null;
            SelectedPort = null;
            PendingCreationPlan = null;
            AddPrinterErrorMessage = null;
            IsAddPrinterConfirming = false;
            IsAddPrinterModalVisible = true;
        });

        await RefreshAddPrinterSourcesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RefreshAddPrinterSourcesAsync(CancellationToken cancellationToken = default)
    {
        if (_creationService == null)
        {
            return;
        }

        UpdateUi(() =>
        {
            IsLoadingAddPrinterSources = true;
            AddPrinterErrorMessage = null;
        });

        try
        {
            var driversTask = _creationService.GetInstalledDriversAsync(cancellationToken);
            var portsTask = _creationService.GetExistingPortsAsync(cancellationToken);

            await Task.WhenAll(driversTask, portsTask).ConfigureAwait(false);

            var drivers = await driversTask.ConfigureAwait(false);
            var ports = await portsTask.ConfigureAwait(false);

            UpdateUi(() =>
            {
                AvailableDrivers.Clear();
                foreach (var driver in drivers)
                {
                    AvailableDrivers.Add(driver);
                }

                AvailablePorts.Clear();
                foreach (var port in ports)
                {
                    AvailablePorts.Add(port);
                }

                if (SelectedDriver != null)
                {
                    SelectedDriver = AvailableDrivers.FirstOrDefault(d => string.Equals(d.Name, SelectedDriver.Name, StringComparison.OrdinalIgnoreCase));
                }

                if (SelectedPort != null)
                {
                    SelectedPort = AvailablePorts.FirstOrDefault(p => string.Equals(p.Name, SelectedPort.Name, StringComparison.OrdinalIgnoreCase));
                }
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
                AddPrinterErrorMessage = $"Failed to load drivers and ports: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsLoadingAddPrinterSources = false;
            });
        }
    }

    public async Task AnalyzeAddPrinterAsync(CancellationToken cancellationToken = default)
    {
        if (_creationService == null)
        {
            return;
        }

        string queueName = (AddPrinterQueueName ?? string.Empty).Trim();
        string driverName = SelectedDriver?.Name ?? string.Empty;
        string portName = SelectedPort?.Name ?? string.Empty;

        UpdateUi(() =>
        {
            IsAnalyzingAddPrinter = true;
            AddPrinterErrorMessage = null;
        });

        try
        {
            var request = new PrinterQueueCreationRequest
            {
                QueueName = queueName,
                DriverName = driverName,
                PortName = portName
            };

            var plan = await _creationService.AnalyzePrinterQueueCreationAsync(request, cancellationToken).ConfigureAwait(false);
            if (!plan.CanApply)
            {
                UpdateUi(() =>
                {
                    AddPrinterErrorMessage = plan.Assessment;
                    PendingCreationPlan = null;
                    IsAddPrinterConfirming = false;
                });
                return;
            }

            UpdateUi(() =>
            {
                PendingCreationPlan = plan;
                IsAddPrinterConfirming = true;
                AddPrinterErrorMessage = null;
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
                AddPrinterErrorMessage = $"Failed to analyze queue creation: {ex.Message}";
                PendingCreationPlan = null;
                IsAddPrinterConfirming = false;
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsAnalyzingAddPrinter = false;
            });
        }
    }

    public void BackToAddPrinterInputs()
    {
        IsAddPrinterConfirming = false;
        AddPrinterErrorMessage = null;
    }

    public async Task ConfirmCreatePrinterAsync(CancellationToken cancellationToken = default)
    {
        if (_creationService == null || PendingCreationPlan == null)
        {
            return;
        }

        var plan = PendingCreationPlan;

        UpdateUi(() =>
        {
            IsCreatingPrinter = true;
            AddPrinterErrorMessage = null;
        });

        try
        {
            var result = await _creationService.ApplyPrinterQueueCreationAsync(plan.QueueName, plan, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                UpdateUi(() =>
                {
                    NotificationMessage = $"Printer queue '{plan.QueueName}' was successfully created.";
                    CanRollbackDefault = false;
                    RollbackPrinterName = null;
                    _lastBackup = null;
                    IsAddPrinterModalVisible = false;
                    IsAddPrinterConfirming = false;
                    PendingCreationPlan = null;
                });

                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                UpdateUi(() =>
                {
                    AddPrinterErrorMessage = result.Message;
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
                AddPrinterErrorMessage = $"Failed to create printer queue: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsCreatingPrinter = false;
            });
        }
    }

    public void CancelAddPrinter()
    {
        IsAddPrinterModalVisible = false;
        IsAddPrinterConfirming = false;
        PendingCreationPlan = null;
        AddPrinterErrorMessage = null;
        AddPrinterQueueName = string.Empty;
        SelectedDriver = null;
        SelectedPort = null;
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
