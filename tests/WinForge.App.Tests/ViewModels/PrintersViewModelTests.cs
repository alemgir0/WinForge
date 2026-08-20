using WinForge.App.Tests.Fakes;
using WinForge.App.ViewModels;
using WinForge.Core.Printing;
using WinForge.Modules.Printers;

namespace WinForge.App.Tests.ViewModels;

public sealed class PrintersViewModelTests
{
    [Fact]
    public void InitialState_IsCorrect()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        Assert.Empty(vm.Printers);
        Assert.Equal(0, vm.PrinterCount);
        Assert.False(vm.IsLoading);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.HasError);
        Assert.False(vm.HasPrinters);
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public async Task RefreshAsync_PopulatesPrintersAndUpdatesProperties()
    {
        var p1 = new PrinterQueueInfo
        {
            Name = "HP OfficeJet",
            IsDefault = true,
            DriverName = "HP PCL6",
            PortName = "WSD-1",
            Status = PrinterQueueStatus.None,
            JobCount = 0
        };
        var p2 = new PrinterQueueInfo
        {
            Name = "Canon Copier",
            IsDefault = false,
            DriverName = "Canon Generic",
            PortName = "IP_192.168.1.100",
            Status = PrinterQueueStatus.Offline,
            JobCount = 2
        };

        var provider = new FakePrinterInventoryProvider([p1, p2]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.Equal(2, vm.PrinterCount);
        Assert.Equal(2, vm.Printers.Count);
        Assert.True(vm.HasPrinters);
        Assert.False(vm.IsEmpty);
        Assert.False(vm.IsLoading);
        Assert.False(vm.HasError);
        Assert.Null(vm.ErrorMessage);

        Assert.Equal("HP OfficeJet", vm.Printers[0].Name);
        Assert.True(vm.Printers[0].IsDefault);
        Assert.Equal("Ready", vm.Printers[0].StatusText);

        Assert.Equal("Canon Copier", vm.Printers[1].Name);
        Assert.False(vm.Printers[1].IsDefault);
        Assert.Equal("Offline", vm.Printers[1].StatusText);
    }

    [Fact]
    public async Task RefreshAsync_WhenEmpty_SetsIsEmptyTrue()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.Empty(vm.Printers);
        Assert.Equal(0, vm.PrinterCount);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasPrinters);
        Assert.False(vm.HasError);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task RefreshAsync_WhenProviderThrows_CapturesErrorGracefully()
    {
        var provider = new FakePrinterInventoryProvider(new InvalidOperationException("Print Spooler RPC failed"));
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        await vm.RefreshAsync();

        Assert.True(vm.HasError);
        Assert.NotNull(vm.ErrorMessage);
        Assert.Contains("Print Spooler RPC failed", vm.ErrorMessage);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task RefreshAsync_WhenCalledConcurrently_PreventsSecondExecution()
    {
        var tcs = new TaskCompletionSource<IReadOnlyList<PrinterQueueInfo>>();
        int callCount = 0;

        var provider = new FakePrinterInventoryProvider(ct =>
        {
            Interlocked.Increment(ref callCount);
            return tcs.Task;
        });
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        var task1 = vm.RefreshAsync();
        var task2 = vm.RefreshAsync();

        tcs.SetResult([]);
        await Task.WhenAll(task1, task2);

        Assert.Equal(1, callCount);
    }

    [Fact]
    public void OpenDetailsCommand_TriggersRequestOpenDetailsEvent()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        string? requestedName = null;
        vm.RequestOpenDetails += name => requestedName = name;

        var item = new PrinterItemViewModel(new PrinterQueueInfo { Name = "Canon MF750C", Status = PrinterQueueStatus.None, JobCount = 0 });
        vm.OpenDetailsCommand.Execute(item);

        Assert.Equal("Canon MF750C", requestedName);

        // Also test passing string directly
        string? requestedString = null;
        vm.RequestOpenDetails += name => requestedString = name;
        vm.OpenDetailsCommand.Execute("HP LaserJet");
        Assert.Equal("HP LaserJet", requestedString);
    }

    [Fact]
    public async Task SetDefaultAsync_WhenSuccessful_UpdatesNotificationAndRefreshesInventory()
    {
        var p1 = new PrinterQueueInfo { Name = "HP OfficeJet", IsDefault = true, Status = PrinterQueueStatus.None, JobCount = 0 };
        var p2 = new PrinterQueueInfo { Name = "Canon Copier", IsDefault = false, Status = PrinterQueueStatus.None, JobCount = 0 };

        var inventoryProvider = new FakePrinterInventoryProvider([p1, p2]);
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var defaultProvider = new FakeDefaultPrinterRemediationProvider();
        var defaultService = new DefaultPrinterRemediationService(defaultProvider);

        var vm = new PrintersViewModel(inventoryService, defaultService);
        await vm.RefreshAsync();

        var canonItem = vm.Printers.First(p => p.Name == "Canon Copier");
        Assert.True(canonItem.CanSetAsDefault);

        await vm.SetDefaultAsync(canonItem);

        Assert.True(vm.HasNotification);
        Assert.Contains("Canon Copier", vm.NotificationMessage);
        Assert.True(vm.CanRollbackDefault);
        Assert.Equal("Old Printer", vm.RollbackPrinterName);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task SetDefaultAsync_WhenPlanCannotApply_SetsNotificationWithoutMutating()
    {
        var p1 = new PrinterQueueInfo { Name = "HP OfficeJet", IsDefault = true, Status = PrinterQueueStatus.None, JobCount = 0 };
        var inventoryProvider = new FakePrinterInventoryProvider([p1]);
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var defaultProvider = new FakeDefaultPrinterRemediationProvider
        {
            PlanFunc = name => new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = name,
                CurrentDefaultPrinterName = name,
                IsAlreadyDefault = true,
                CanApply = false,
                Assessment = $"'{name}' is already the default printer. No changes required."
            }
        };
        var defaultService = new DefaultPrinterRemediationService(defaultProvider);

        var vm = new PrintersViewModel(inventoryService, defaultService);
        await vm.RefreshAsync();

        await vm.SetDefaultAsync("HP OfficeJet");

        Assert.True(vm.HasNotification);
        Assert.Contains("already the default printer", vm.NotificationMessage);
        Assert.False(vm.CanRollbackDefault);
        Assert.Equal(0, defaultProvider.ApplyCalls);
    }

    [Fact]
    public async Task SetDefaultAsync_WhenMutationFails_SetsErrorMessage()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon Copier", IsDefault = false, Status = PrinterQueueStatus.None, JobCount = 0 };
        var inventoryProvider = new FakePrinterInventoryProvider([p1]);
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var defaultProvider = new FakeDefaultPrinterRemediationProvider
        {
            ApplyFunc = p => new DefaultPrinterApplyResult
            {
                Success = false,
                TargetPrinterName = p.TargetPrinterName,
                VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Failed,
                Message = "Win32 error 5: Access denied."
            }
        };
        var defaultService = new DefaultPrinterRemediationService(defaultProvider);

        var vm = new PrintersViewModel(inventoryService, defaultService);
        await vm.RefreshAsync();

        await vm.SetDefaultAsync("Canon Copier");

        Assert.True(vm.HasError);
        Assert.Contains("Access denied", vm.ErrorMessage);
        Assert.False(vm.CanRollbackDefault);
    }

    [Fact]
    public async Task RollbackDefaultAsync_WhenSuccessful_RestoresPreviousDefaultAndClearsBackup()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon Copier", IsDefault = false, Status = PrinterQueueStatus.None, JobCount = 0 };
        var inventoryProvider = new FakePrinterInventoryProvider([p1]);
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var defaultProvider = new FakeDefaultPrinterRemediationProvider();
        var defaultService = new DefaultPrinterRemediationService(defaultProvider);

        var vm = new PrintersViewModel(inventoryService, defaultService);
        await vm.RefreshAsync();

        // 1. Set default to generate backup
        await vm.SetDefaultAsync("Canon Copier");
        Assert.True(vm.CanRollbackDefault);

        // 2. Execute rollback
        await vm.RollbackDefaultAsync();

        Assert.True(vm.HasNotification);
        Assert.Contains("restored", vm.NotificationMessage);
        Assert.False(vm.CanRollbackDefault);
        Assert.Null(vm.RollbackPrinterName);
        Assert.Equal(1, defaultProvider.RollbackCalls);
    }

    [Fact]
    public async Task SetDefaultAsync_WhenCalledAgain_InvalidatesPreviousStaleBackup()
    {
        var p1 = new PrinterQueueInfo { Name = "Printer A", IsDefault = false, Status = PrinterQueueStatus.None, JobCount = 0 };
        var p2 = new PrinterQueueInfo { Name = "Printer B", IsDefault = false, Status = PrinterQueueStatus.None, JobCount = 0 };
        var inventoryProvider = new FakePrinterInventoryProvider([p1, p2]);
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var defaultProvider = new FakeDefaultPrinterRemediationProvider();
        var defaultService = new DefaultPrinterRemediationService(defaultProvider);

        var vm = new PrintersViewModel(inventoryService, defaultService);
        await vm.RefreshAsync();

        // 1. Apply Printer A
        await vm.SetDefaultAsync("Printer A");
        Assert.True(vm.CanRollbackDefault);

        // 2. Start new apply for Printer B where apply fails
        defaultProvider.ApplyFunc = p => new DefaultPrinterApplyResult
        {
            Success = false,
            TargetPrinterName = p.TargetPrinterName,
            VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Failed,
            Message = "Failed"
        };

        await vm.SetDefaultAsync("Printer B");

        // Stale backup from Printer A must be invalidated
        Assert.False(vm.CanRollbackDefault);
        Assert.Null(vm.RollbackPrinterName);
    }

    [Fact]
    public void DismissNotification_ClearsNotificationAndRollbackState()
    {
        var provider = new FakePrinterInventoryProvider([]);
        var service = new PrinterInventoryService(provider);
        var vm = new PrintersViewModel(service);

        vm.DismissNotification();

        Assert.False(vm.HasNotification);
        Assert.Null(vm.NotificationMessage);
        Assert.False(vm.CanRollbackDefault);
        Assert.Null(vm.RollbackPrinterName);
    }

    [Fact]
    public async Task RequestRemovePrinterAsync_WhenValidQueue_ShowsConfirmationModal()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = false, JobCount = 0 };
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([p1]));
        var removalProvider = new FakePrinterRemovalProvider();
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();

        await vm.RequestRemovePrinterAsync("Canon MF750C");

        Assert.True(vm.IsRemovalConfirmationVisible);
        Assert.True(vm.HasPendingRemovalPlan);
        Assert.NotNull(vm.PendingRemovalPlan);
        Assert.Equal("Canon MF750C", vm.PendingRemovalPlan.PrinterName);
        Assert.False(vm.IsRemoving);
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task RequestRemovePrinterAsync_WhenDefaultPrinter_ShowsErrorMessageAndDoesNotShowModal()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = true, JobCount = 0 };
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([p1]));
        var removalProvider = new FakePrinterRemovalProvider
        {
            PlanFunc = name => new PrinterRemovalPlan
            {
                PrinterName = name,
                IsDefault = true,
                CanApply = false,
                Assessment = "This printer is currently the default printer. Set another printer as default before removing it."
            }
        };
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();

        await vm.RequestRemovePrinterAsync("Canon MF750C");

        Assert.False(vm.IsRemovalConfirmationVisible);
        Assert.False(vm.HasPendingRemovalPlan);
        Assert.Null(vm.PendingRemovalPlan);
        Assert.True(vm.HasError);
        Assert.Contains("default printer", vm.ErrorMessage);
    }

    [Fact]
    public async Task RequestRemovePrinterAsync_WhenPendingJobs_ShowsErrorMessageAndDoesNotShowModal()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = false, JobCount = 3 };
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([p1]));
        var removalProvider = new FakePrinterRemovalProvider
        {
            PlanFunc = name => new PrinterRemovalPlan
            {
                PrinterName = name,
                ActiveJobCount = 3,
                CanApply = false,
                Assessment = "Queue has 3 active or pending print jobs."
            }
        };
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();

        await vm.RequestRemovePrinterAsync("Canon MF750C");

        Assert.False(vm.IsRemovalConfirmationVisible);
        Assert.False(vm.HasPendingRemovalPlan);
        Assert.Null(vm.PendingRemovalPlan);
        Assert.True(vm.HasError);
        Assert.Contains("active or pending print jobs", vm.ErrorMessage);
    }

    [Fact]
    public async Task CancelRemovePrinter_HidesConfirmationModalAndClearsPlan()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = false, JobCount = 0 };
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([p1]));
        var removalProvider = new FakePrinterRemovalProvider();
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();
        await vm.RequestRemovePrinterAsync("Canon MF750C");

        Assert.True(vm.IsRemovalConfirmationVisible);

        vm.CancelRemovePrinter();

        Assert.False(vm.IsRemovalConfirmationVisible);
        Assert.False(vm.HasPendingRemovalPlan);
        Assert.Null(vm.PendingRemovalPlan);
    }

    [Fact]
    public async Task ConfirmRemovePrinterAsync_WhenSuccessful_RemovesQueueAndRefreshesInventory()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = false, JobCount = 0 };
        var p2 = new PrinterQueueInfo { Name = "HP OfficeJet", DriverName = "HP Driver", PortName = "IP_1", IsDefault = true, JobCount = 0 };

        var currentPrinters = new List<PrinterQueueInfo> { p1, p2 };
        var inventoryProvider = new FakePrinterInventoryProvider(_ => Task.FromResult<IReadOnlyList<PrinterQueueInfo>>(currentPrinters.ToList()));
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var removalProvider = new FakePrinterRemovalProvider
        {
            ApplyFunc = plan =>
            {
                // Simulate queue removal from system inventory
                currentPrinters.Remove(p1);
                return new PrinterRemovalApplyResult
                {
                    Success = true,
                    PrinterName = plan.PrinterName,
                    VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Succeeded,
                    Message = $"Successfully removed printer queue '{plan.PrinterName}'."
                };
            }
        };
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();
        Assert.Equal(2, vm.PrinterCount);

        await vm.RequestRemovePrinterAsync("Canon MF750C");
        Assert.True(vm.IsRemovalConfirmationVisible);

        await vm.ConfirmRemovePrinterAsync();

        Assert.False(vm.IsRemovalConfirmationVisible);
        Assert.Null(vm.PendingRemovalPlan);
        Assert.True(vm.HasNotification);
        Assert.Contains("successfully removed", vm.NotificationMessage);
        Assert.Equal(1, vm.PrinterCount);
        Assert.Equal("HP OfficeJet", vm.Printers[0].Name);
    }

    [Fact]
    public async Task ConfirmRemovePrinterAsync_WhenApplyFails_DisplaysErrorMessageAndLeavesInventory()
    {
        var p1 = new PrinterQueueInfo { Name = "Canon MF750C", DriverName = "Canon XPS", PortName = "WSD-1", IsDefault = false, JobCount = 0 };
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([p1]));

        var removalProvider = new FakePrinterRemovalProvider
        {
            ApplyFunc = plan => new PrinterRemovalApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Failed,
                Message = "DeletePrinter failed: Win32 error 5 (Access is denied)."
            }
        };
        var removalService = new PrinterRemovalService(removalProvider);

        var vm = new PrintersViewModel(inventoryService, removalService: removalService);
        await vm.RefreshAsync();
        await vm.RequestRemovePrinterAsync("Canon MF750C");

        await vm.ConfirmRemovePrinterAsync();

        Assert.False(vm.IsRemovalConfirmationVisible);
        Assert.Null(vm.PendingRemovalPlan);
        Assert.True(vm.HasError);
        Assert.Contains("Access is denied", vm.ErrorMessage);
        Assert.Equal(1, vm.PrinterCount);
    }

    [Fact]
    public async Task OpenAddPrinterAsync_LoadsDriversAndPortsAndShowsModal()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider();
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);

        await vm.OpenAddPrinterAsync();

        Assert.True(vm.IsAddPrinterModalVisible);
        Assert.False(vm.IsAddPrinterConfirming);
        Assert.Equal(2, vm.AvailableDrivers.Count);
        Assert.Equal(2, vm.AvailablePorts.Count);
        Assert.Equal(1, creationProvider.DriversCalls);
        Assert.Equal(1, creationProvider.PortsCalls);
        Assert.Null(vm.AddPrinterErrorMessage);
    }

    [Fact]
    public async Task AnalyzeAddPrinterAsync_WhenInputsValid_TransitionsToConfirmationStep()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider();
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.OpenAddPrinterAsync();

        vm.AddPrinterQueueName = "Accounting PDF";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];

        Assert.True(vm.CanAnalyzeAddPrinter);

        await vm.AnalyzeAddPrinterAsync();

        Assert.True(vm.IsAddPrinterConfirming);
        Assert.NotNull(vm.PendingCreationPlan);
        Assert.Equal("Accounting PDF", vm.PendingCreationPlan.QueueName);
        Assert.Null(vm.AddPrinterErrorMessage);
    }

    [Fact]
    public async Task AnalyzeAddPrinterAsync_WhenPlanCannotApply_DisplaysErrorMessageInsideModal()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = false,
                PortExists = true,
                QueueAlreadyExists = false,
                CanApply = false,
                Assessment = "Driver is missing."
            }
        };
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.OpenAddPrinterAsync();

        vm.AddPrinterQueueName = "Office Printer";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];

        await vm.AnalyzeAddPrinterAsync();

        Assert.False(vm.IsAddPrinterConfirming);
        Assert.Null(vm.PendingCreationPlan);
        Assert.True(vm.HasAddPrinterError);
        Assert.Contains("Driver is missing", vm.AddPrinterErrorMessage);
    }

    [Fact]
    public async Task BackToAddPrinterInputs_ReturnsToStep1()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider();
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.OpenAddPrinterAsync();

        vm.AddPrinterQueueName = "Accounting PDF";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];

        await vm.AnalyzeAddPrinterAsync();
        Assert.True(vm.IsAddPrinterConfirming);

        vm.BackToAddPrinterInputs();
        Assert.False(vm.IsAddPrinterConfirming);
    }

    [Fact]
    public async Task CancelAddPrinter_ClosesModalAndResetsInputs()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider();
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.OpenAddPrinterAsync();

        vm.AddPrinterQueueName = "Accounting PDF";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];

        await vm.AnalyzeAddPrinterAsync();
        Assert.True(vm.IsAddPrinterModalVisible);

        vm.CancelAddPrinter();

        Assert.False(vm.IsAddPrinterModalVisible);
        Assert.False(vm.IsAddPrinterConfirming);
        Assert.Null(vm.PendingCreationPlan);
        Assert.Empty(vm.AddPrinterQueueName);
    }

    [Fact]
    public async Task ConfirmCreatePrinterAsync_WhenSuccessful_CreatesQueueRefreshesInventoryAndShowsNotification()
    {
        var currentPrinters = new List<PrinterQueueInfo>();
        var inventoryProvider = new FakePrinterInventoryProvider(_ => Task.FromResult<IReadOnlyList<PrinterQueueInfo>>(currentPrinters.ToList()));
        var inventoryService = new PrinterInventoryService(inventoryProvider);

        var creationProvider = new FakePrinterQueueCreationProvider
        {
            ApplyFunc = plan =>
            {
                currentPrinters.Add(new PrinterQueueInfo
                {
                    Name = plan.QueueName,
                    DriverName = plan.DriverName,
                    PortName = plan.PortName,
                    IsDefault = false,
                    JobCount = 0
                });

                return new PrinterQueueCreationApplyResult
                {
                    Success = true,
                    QueueName = plan.QueueName,
                    Receipt = new PrinterQueueCreationReceipt
                    {
                        QueueName = plan.QueueName,
                        DriverName = plan.DriverName,
                        PortName = plan.PortName,
                        PrintProcessor = plan.PrintProcessor,
                        DataType = plan.DataType
                    },
                    VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Succeeded,
                    Message = $"Successfully created printer queue '{plan.QueueName}'."
                };
            }
        };
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.RefreshAsync();
        Assert.Equal(0, vm.PrinterCount);

        await vm.OpenAddPrinterAsync();
        vm.AddPrinterQueueName = "Accounting PDF";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];
        await vm.AnalyzeAddPrinterAsync();

        await vm.ConfirmCreatePrinterAsync();

        Assert.False(vm.IsAddPrinterModalVisible);
        Assert.True(vm.HasNotification);
        Assert.Contains("successfully created", vm.NotificationMessage);
        Assert.Equal(1, vm.PrinterCount);
        Assert.Equal("Accounting PDF", vm.Printers[0].Name);
    }

    [Fact]
    public async Task ConfirmCreatePrinterAsync_WhenApplyFails_DisplaysErrorMessageInsideModal()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var creationProvider = new FakePrinterQueueCreationProvider
        {
            ApplyFunc = plan => new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Failed,
                Message = "AddPrinter failed: Win32 error 5 (Access is denied)."
            }
        };
        var creationService = new PrinterQueueCreationService(creationProvider);

        var vm = new PrintersViewModel(inventoryService, creationService: creationService);
        await vm.OpenAddPrinterAsync();
        vm.AddPrinterQueueName = "Accounting PDF";
        vm.SelectedDriver = vm.AvailableDrivers[0];
        vm.SelectedPort = vm.AvailablePorts[0];
        await vm.AnalyzeAddPrinterAsync();

        await vm.ConfirmCreatePrinterAsync();

        Assert.True(vm.IsAddPrinterModalVisible);
        Assert.True(vm.HasAddPrinterError);
        Assert.Contains("Access is denied", vm.AddPrinterErrorMessage);
    }

    [Fact]
    public async Task OpenAddPortAsync_ShowsModalWithDefaults()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider();
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);

        await vm.OpenAddPortAsync();

        Assert.True(vm.IsAddPortModalVisible);
        Assert.False(vm.IsAddPortConfirming);
        Assert.Equal(string.Empty, vm.AddPortIPv4Address);
        Assert.Equal("9100", vm.AddPortTcpPort);
        Assert.Equal(string.Empty, vm.AddPortName);
        Assert.Null(vm.AddPortErrorMessage);
        Assert.False(vm.CanAnalyzeAddPort);
    }

    [Fact]
    public void AddPortIPv4Address_WhenChanged_UpdatesSuggestedPortName()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var vm = new PrintersViewModel(inventoryService);

        vm.AddPortIPv4Address = "192.168.2.50";

        Assert.Equal("IP_192.168.2.50", vm.AddPortName);
        Assert.True(vm.CanAnalyzeAddPort);
    }

    [Fact]
    public void AddPortTcpPort_WhenChangedToCustom_UpdatesSuggestedPortNameWithPortSuffix()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var vm = new PrintersViewModel(inventoryService);

        vm.AddPortIPv4Address = "192.168.2.50";
        Assert.Equal("IP_192.168.2.50", vm.AddPortName);

        vm.AddPortTcpPort = "9101";
        Assert.Equal("IP_192.168.2.50_9101", vm.AddPortName);

        vm.AddPortTcpPort = "9100";
        Assert.Equal("IP_192.168.2.50", vm.AddPortName);
    }

    [Fact]
    public void OnPortNameUserEdited_PreventsAutoOverwriteOnIpChange()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var vm = new PrintersViewModel(inventoryService);

        vm.AddPortIPv4Address = "192.168.2.50";
        Assert.Equal("IP_192.168.2.50", vm.AddPortName);

        vm.OnPortNameUserEdited("MyCustomPort");
        Assert.Equal("MyCustomPort", vm.AddPortName);

        vm.AddPortIPv4Address = "10.0.0.1";
        Assert.Equal("MyCustomPort", vm.AddPortName);
    }

    [Fact]
    public async Task AnalyzeAddPortAsync_WhenInputsValid_TransitionsToConfirmationStep()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider();
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.OpenAddPortAsync();

        vm.AddPortIPv4Address = "192.168.2.50";
        Assert.True(vm.CanAnalyzeAddPort);

        await vm.AnalyzeAddPortAsync();

        Assert.True(vm.IsAddPortConfirming);
        Assert.NotNull(vm.PendingPortCreationPlan);
        Assert.Equal("IP_192.168.2.50", vm.PendingPortCreationPlan.PortName);
        Assert.Equal("192.168.2.50", vm.PendingPortCreationPlan.IPv4Address);
        Assert.Equal(9100, vm.PendingPortCreationPlan.TcpPort);
        Assert.Null(vm.AddPortErrorMessage);
    }

    [Fact]
    public async Task AnalyzeAddPortAsync_WhenPlanCannotApply_DisplaysErrorMessageInsideModal()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider
        {
            PlanFunc = req => new TcpIpPrinterPortCreationPlan
            {
                PortName = req.PortName,
                IPv4Address = req.IPv4Address,
                TcpPort = req.TcpPort,
                CanApply = false,
                Assessment = "Duplicate port name."
            }
        };
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.OpenAddPortAsync();

        vm.AddPortIPv4Address = "192.168.2.50";
        await vm.AnalyzeAddPortAsync();

        Assert.False(vm.IsAddPortConfirming);
        Assert.Null(vm.PendingPortCreationPlan);
        Assert.True(vm.HasAddPortError);
        Assert.Contains("Duplicate port name", vm.AddPortErrorMessage);
    }

    [Fact]
    public async Task BackToAddPortInputs_ReturnsToStep1()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider();
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.OpenAddPortAsync();

        vm.AddPortIPv4Address = "192.168.2.50";
        await vm.AnalyzeAddPortAsync();
        Assert.True(vm.IsAddPortConfirming);

        vm.BackToAddPortInputs();
        Assert.False(vm.IsAddPortConfirming);
    }

    [Fact]
    public async Task CancelAddPort_ClosesModalAndResetsInputs()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider();
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.OpenAddPortAsync();

        vm.AddPortIPv4Address = "192.168.2.50";
        await vm.AnalyzeAddPortAsync();
        Assert.True(vm.IsAddPortModalVisible);

        vm.CancelAddPort();

        Assert.False(vm.IsAddPortModalVisible);
        Assert.False(vm.IsAddPortConfirming);
        Assert.Null(vm.PendingPortCreationPlan);
        Assert.Empty(vm.AddPortIPv4Address);
        Assert.Empty(vm.AddPortName);
    }

    [Fact]
    public async Task ConfirmCreatePortAsync_WhenSuccessful_ShowsNotificationAndClosesModalWithoutCreatingQueue()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider();
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.RefreshAsync();
        Assert.Equal(0, vm.PrinterCount);

        await vm.OpenAddPortAsync();
        vm.AddPortIPv4Address = "192.168.2.50";
        await vm.AnalyzeAddPortAsync();

        await vm.ConfirmCreatePortAsync();

        Assert.False(vm.IsAddPortModalVisible);
        Assert.True(vm.HasNotification);
        Assert.Contains("successfully created", vm.NotificationMessage);
        Assert.Equal(1, portProvider.ApplyCalls);

        // Crucial verification: Port creation MUST NOT create any printer queue
        Assert.Equal(0, vm.PrinterCount);
        Assert.Empty(vm.Printers);
    }

    [Fact]
    public async Task ConfirmCreatePortAsync_WhenApplyFails_DisplaysErrorMessageInsideModal()
    {
        var inventoryService = new PrinterInventoryService(new FakePrinterInventoryProvider([]));
        var portProvider = new FakeTcpIpPrinterPortCreationProvider
        {
            ApplyFunc = plan => new TcpIpPrinterPortCreationApplyResult
            {
                Success = false,
                PortName = plan.PortName,
                VerificationStatus = WinForge.Core.Remediation.RemediationVerificationStatus.Failed,
                Message = "Access is denied (Win32 error 5)."
            }
        };
        var portService = new TcpIpPrinterPortCreationService(portProvider);

        var vm = new PrintersViewModel(inventoryService, portCreationService: portService);
        await vm.OpenAddPortAsync();
        vm.AddPortIPv4Address = "192.168.2.50";
        await vm.AnalyzeAddPortAsync();

        await vm.ConfirmCreatePortAsync();

        Assert.True(vm.IsAddPortModalVisible);
        Assert.True(vm.HasAddPortError);
        Assert.Contains("Access is denied", vm.AddPortErrorMessage);
    }
}
