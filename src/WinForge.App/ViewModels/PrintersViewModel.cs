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
    private readonly TcpIpPrinterPortCreationService? _portCreationService;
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

    // Add TCP/IP Port state
    private bool _isAddPortModalVisible;
    private bool _isAddPortConfirming;
    private bool _isAnalyzingAddPort;
    private bool _isCreatingPort;
    private string _addPortIPv4Address = string.Empty;
    private string _addPortTcpPort = "9100";
    private string _addPortName = string.Empty;
    private bool _isPortNameManuallyEdited;
    private TcpIpPrinterPortCreationPlan? _pendingPortCreationPlan;
    private string? _addPortErrorMessage;

    public PrintersViewModel(
        PrinterInventoryService inventoryService,
        DefaultPrinterRemediationService? defaultPrinterService = null,
        PrinterRemovalService? removalService = null,
        PrinterQueueCreationService? creationService = null,
        TcpIpPrinterPortCreationService? portCreationService = null)
    {
        _inventoryService = inventoryService ?? throw new ArgumentNullException(nameof(inventoryService));
        _defaultPrinterService = defaultPrinterService;
        _removalService = removalService;
        _creationService = creationService;
        _portCreationService = portCreationService;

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

        // Add TCP/IP Port commands
        OpenAddPortCommand = new RelayCommand(async _ => await OpenAddPortAsync());
        AnalyzeAddPortCommand = new RelayCommand(async _ => await AnalyzeAddPortAsync());
        BackToAddPortInputsCommand = new RelayCommand(_ => BackToAddPortInputs());
        ConfirmCreatePortCommand = new RelayCommand(async _ => await ConfirmCreatePortAsync());
        CancelAddPortCommand = new RelayCommand(_ => CancelAddPort());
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

    // Add TCP/IP Port properties
    public bool IsAddPortModalVisible
    {
        get => _isAddPortModalVisible;
        private set => SetField(ref _isAddPortModalVisible, value);
    }

    public bool IsAddPortConfirming
    {
        get => _isAddPortConfirming;
        private set => SetField(ref _isAddPortConfirming, value);
    }

    public bool IsAnalyzingAddPort
    {
        get => _isAnalyzingAddPort;
        private set => SetField(ref _isAnalyzingAddPort, value);
    }

    public bool IsCreatingPort
    {
        get => _isCreatingPort;
        private set => SetField(ref _isCreatingPort, value);
    }

    public string AddPortIPv4Address
    {
        get => _addPortIPv4Address;
        set
        {
            if (SetField(ref _addPortIPv4Address, value))
            {
                if (!_isPortNameManuallyEdited)
                {
                    UpdateSuggestedPortName();
                }
                OnPropertyChanged(nameof(CanAnalyzeAddPort));
            }
        }
    }

    public string AddPortTcpPort
    {
        get => _addPortTcpPort;
        set
        {
            if (SetField(ref _addPortTcpPort, value))
            {
                if (!_isPortNameManuallyEdited)
                {
                    UpdateSuggestedPortName();
                }
                OnPropertyChanged(nameof(CanAnalyzeAddPort));
            }
        }
    }

    public string AddPortName
    {
        get => _addPortName;
        set
        {
            if (SetField(ref _addPortName, value))
            {
                OnPropertyChanged(nameof(CanAnalyzeAddPort));
            }
        }
    }

    public void OnPortNameUserEdited(string newName)
    {
        _isPortNameManuallyEdited = true;
        AddPortName = newName;
    }

    public TcpIpPrinterPortCreationPlan? PendingPortCreationPlan
    {
        get => _pendingPortCreationPlan;
        private set
        {
            if (SetField(ref _pendingPortCreationPlan, value))
            {
                OnPropertyChanged(nameof(HasPendingPortCreationPlan));
            }
        }
    }

    public bool HasPendingPortCreationPlan => PendingPortCreationPlan != null;

    public string? AddPortErrorMessage
    {
        get => _addPortErrorMessage;
        private set
        {
            if (SetField(ref _addPortErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasAddPortError));
            }
        }
    }

    public bool HasAddPortError => !string.IsNullOrWhiteSpace(AddPortErrorMessage);

    public bool CanAnalyzeAddPort =>
        !string.IsNullOrWhiteSpace(AddPortIPv4Address) &&
        !string.IsNullOrWhiteSpace(AddPortName) &&
        int.TryParse(AddPortTcpPort, out int p) &&
        p >= 1 && p <= 65535 &&
        !IsAnalyzingAddPort &&
        !IsCreatingPort;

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

    // Add TCP/IP Port commands
    public ICommand OpenAddPortCommand { get; }
    public ICommand AnalyzeAddPortCommand { get; }
    public ICommand BackToAddPortInputsCommand { get; }
    public ICommand ConfirmCreatePortCommand { get; }
    public ICommand CancelAddPortCommand { get; }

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

    // Add TCP/IP Port methods
    private void UpdateSuggestedPortName()
    {
        string ip = (_addPortIPv4Address ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(ip))
        {
            AddPortName = string.Empty;
            return;
        }

        if (int.TryParse(_addPortTcpPort, out int port) && port != 9100 && port >= 1 && port <= 65535)
        {
            AddPortName = $"IP_{ip}_{port}";
        }
        else
        {
            AddPortName = $"IP_{ip}";
        }
    }

    public async Task OpenAddPortAsync(CancellationToken cancellationToken = default)
    {
        UpdateUi(() =>
        {
            _isPortNameManuallyEdited = false;
            AddPortIPv4Address = string.Empty;
            AddPortTcpPort = "9100";
            AddPortName = string.Empty;
            PendingPortCreationPlan = null;
            AddPortErrorMessage = null;
            IsAddPortConfirming = false;
            IsAddPortModalVisible = true;
        });

        await Task.CompletedTask;
    }

    public async Task AnalyzeAddPortAsync(CancellationToken cancellationToken = default)
    {
        if (_portCreationService == null)
        {
            return;
        }

        string portName = (AddPortName ?? string.Empty).Trim();
        string ipAddress = (AddPortIPv4Address ?? string.Empty).Trim();
        if (!int.TryParse(AddPortTcpPort, out int tcpPort))
        {
            tcpPort = 9100;
        }

        UpdateUi(() =>
        {
            IsAnalyzingAddPort = true;
            AddPortErrorMessage = null;
        });

        try
        {
            var request = new TcpIpPrinterPortCreationRequest
            {
                PortName = portName,
                IPv4Address = ipAddress,
                TcpPort = tcpPort
            };

            var plan = await _portCreationService.AnalyzeTcpIpPrinterPortCreationAsync(request, cancellationToken).ConfigureAwait(false);
            if (!plan.CanApply)
            {
                UpdateUi(() =>
                {
                    AddPortErrorMessage = plan.Assessment;
                    PendingPortCreationPlan = null;
                    IsAddPortConfirming = false;
                });
                return;
            }

            UpdateUi(() =>
            {
                PendingPortCreationPlan = plan;
                IsAddPortConfirming = true;
                AddPortErrorMessage = null;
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
                AddPortErrorMessage = $"Failed to analyze port creation: {ex.Message}";
                PendingPortCreationPlan = null;
                IsAddPortConfirming = false;
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsAnalyzingAddPort = false;
            });
        }
    }

    public void BackToAddPortInputs()
    {
        IsAddPortConfirming = false;
        AddPortErrorMessage = null;
    }

    public async Task ConfirmCreatePortAsync(CancellationToken cancellationToken = default)
    {
        if (_portCreationService == null || PendingPortCreationPlan == null)
        {
            return;
        }

        var plan = PendingPortCreationPlan;

        UpdateUi(() =>
        {
            IsCreatingPort = true;
            AddPortErrorMessage = null;
        });

        try
        {
            var result = await _portCreationService.ApplyTcpIpPrinterPortCreationAsync(plan.PortName, plan, cancellationToken).ConfigureAwait(false);
            if (result.Success)
            {
                UpdateUi(() =>
                {
                    NotificationMessage = $"Standard TCP/IP printer port '{plan.PortName}' was successfully created.";
                    CanRollbackDefault = false;
                    RollbackPrinterName = null;
                    _lastBackup = null;
                    IsAddPortModalVisible = false;
                    IsAddPortConfirming = false;
                    PendingPortCreationPlan = null;
                });
            }
            else
            {
                UpdateUi(() =>
                {
                    AddPortErrorMessage = result.Message;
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
                AddPortErrorMessage = $"Failed to create printer port: {ex.Message}";
            });
        }
        finally
        {
            UpdateUi(() =>
            {
                IsCreatingPort = false;
            });
        }
    }

    public void CancelAddPort()
    {
        IsAddPortModalVisible = false;
        IsAddPortConfirming = false;
        PendingPortCreationPlan = null;
        AddPortErrorMessage = null;
        AddPortIPv4Address = string.Empty;
        AddPortTcpPort = "9100";
        AddPortName = string.Empty;
        _isPortNameManuallyEdited = false;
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
