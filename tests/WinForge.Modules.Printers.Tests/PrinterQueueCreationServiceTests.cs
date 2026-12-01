using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterQueueCreationServiceTests
{
    [Fact]
    public async Task GetInstalledDriversAsync_DelegatesToProvider()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var drivers = await service.GetInstalledDriversAsync();

        Assert.Equal(1, fakeProvider.DriversCalls);
        Assert.Equal(2, drivers.Count);
        Assert.Contains(drivers, d => d.Name == "Microsoft Print To PDF");
    }

    [Fact]
    public async Task GetExistingPortsAsync_DelegatesToProvider()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var ports = await service.GetExistingPortsAsync();

        Assert.Equal(1, fakeProvider.PortsCalls);
        Assert.Equal(2, ports.Count);
        Assert.Contains(ports, p => p.Name == "PORTPROMPT:");
    }

    [Fact]
    public async Task Analyze_WhenDriverAndPortExistAndConfigResolved_ReturnsApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Accounting PDF",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.Equal(1, fakeProvider.PlanCalls);
        Assert.True(plan.CanApply);
        Assert.True(plan.DriverExists);
        Assert.True(plan.PortExists);
        Assert.False(plan.QueueAlreadyExists);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.Equal("winprint", plan.PrintProcessor);
        Assert.Equal("RAW", plan.DataType);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
    }

    [Fact]
    public async Task Analyze_WhenQueueNameEmptyOrWhitespace_ReturnsNonApplicablePlanWithoutCallingProvider()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "   ",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.Equal(0, fakeProvider.PlanCalls);
        Assert.False(plan.CanApply);
        Assert.Contains("cannot be empty", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverMissing_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Office Canon",
            DriverName = "NonExistent Driver",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.DriverExists);
    }

    [Fact]
    public async Task Analyze_WhenPortMissing_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Office Canon",
            DriverName = "Microsoft Print To PDF",
            PortName = "NONEXISTENT_PORT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.PortExists);
    }

    [Fact]
    public async Task Analyze_WhenQueueAlreadyExists_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = true,
                PrintConfigurationResolved = true,
                CanApply = false,
                Assessment = $"A printer queue named '{req.QueueName}' already exists."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Existing Queue",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.True(plan.QueueAlreadyExists);
    }

    [Fact]
    public async Task Analyze_WhenDriverUsesDriverInfo8Resolution_ReturnsApplicablePlanWithConcreteConfiguration()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                PrintProcessor = "winprint",
                DataType = "RAW",
                DataTypeResolution = PrinterQueueDataTypeResolution.Explicit,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = true,
                CanApply = true,
                PlannedChanges =
                [
                    new RemediationPlanItem
                    {
                        Layer = "Windows Printer Queue",
                        SettingName = "Installed Queue",
                        CurrentValue = "Absent",
                        TargetValue = "Present",
                        Action = RemediationAction.Update,
                        Notes = $"Create printer queue '{req.QueueName}' using driver '{req.DriverName}', port '{req.PortName}', print processor 'winprint', data type 'RAW'."
                    }
                ],
                Assessment = $"Ready to create printer queue '{req.QueueName}' using driver '{req.DriverName}' and port '{req.PortName}'."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "MF750C II Series",
            DriverName = "Canon Office XPS Class Driver",
            PortName = "192.168.2.190"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.True(plan.CanApply);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.Equal("winprint", plan.PrintProcessor);
        Assert.Equal("RAW", plan.DataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, plan.DataTypeResolution);
        Assert.Contains("Ready to create", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverUsesDriverInfo8WindowsDefaultDataType_ReturnsApplicablePlanWithWindowsDefaultResolution()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                PrintProcessor = "winprint",
                DataType = "Windows default (resolved during creation)",
                DataTypeResolution = PrinterQueueDataTypeResolution.WindowsDefault,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = true,
                CanApply = true,
                PlannedChanges =
                [
                    new RemediationPlanItem
                    {
                        Layer = "Windows Printer Queue",
                        SettingName = "Installed Queue",
                        CurrentValue = "Absent",
                        TargetValue = "Present",
                        Action = RemediationAction.Update,
                        Notes = $"Create printer queue '{req.QueueName}' using driver '{req.DriverName}', port '{req.PortName}', print processor 'winprint', with data type resolved by Windows Print Spooler defaults."
                    }
                ],
                Assessment = $"Ready to create printer queue '{req.QueueName}' using driver '{req.DriverName}' and port '{req.PortName}'."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Samsung C410 Queue",
            DriverName = "Samsung C410 Series Class Driver",
            PortName = "192.168.2.191"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.True(plan.CanApply);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.Equal("winprint", plan.PrintProcessor);
        Assert.Equal("Windows default (resolved during creation)", plan.DataType);
        Assert.Equal(PrinterQueueDataTypeResolution.WindowsDefault, plan.DataTypeResolution);
        Assert.Contains("Ready to create", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverHasQueueWithBlankDataType_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = $"One or more existing printer queues using driver '{req.DriverName}' have incomplete print processor or data type configurations."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "New Queue",
            DriverName = "Driver With Blank DataType",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.Contains("incomplete print processor or data type configurations", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverHasQueueWithBlankPrintProcessor_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = $"One or more existing printer queues using driver '{req.DriverName}' have incomplete print processor or data type configurations."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "New Queue",
            DriverName = "Driver With Blank Processor",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.Contains("incomplete print processor or data type configurations", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverHasOneCompleteAndOneIncompleteQueue_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = $"One or more existing printer queues using driver '{req.DriverName}' have incomplete print processor or data type configurations."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "New Queue",
            DriverName = "Mixed Driver",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.Contains("incomplete print processor or data type configurations", plan.Assessment);
    }

    [Fact]
    public async Task Analyze_WhenDriverHasConflictingQueueTemplates_ReturnsNonApplicablePlan()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            PlanFunc = req => new PrinterQueueCreationPlan
            {
                QueueName = req.QueueName,
                DriverName = req.DriverName,
                PortName = req.PortName,
                DriverExists = true,
                PortExists = true,
                QueueAlreadyExists = false,
                PrintConfigurationResolved = false,
                CanApply = false,
                Assessment = $"The installed driver '{req.DriverName}' has ambiguous queue configurations across existing queues."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "New Queue",
            DriverName = "Ambiguous Driver",
            PortName = "PORTPROMPT:"
        };

        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        Assert.False(plan.CanApply);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.Contains("ambiguous queue configurations", plan.Assessment);
    }

    [Fact]
    public async Task Apply_WhenPrintConfigurationNotResolved_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Accounting PDF",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:",
            DriverExists = true,
            PortExists = true,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = false,
            PrintProcessor = "",
            DataType = "",
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Printer Queue",
                    SettingName = "Installed Queue",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Accounting PDF", plan));

        Assert.Contains("print processor and data type configuration could not be safely resolved", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenPlanValid_CallsProviderAndReturnsSuccess()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Accounting PDF",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };
        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        var result = await service.ApplyPrinterQueueCreationAsync("Accounting PDF", plan);

        Assert.Equal(1, fakeProvider.ApplyCalls);
        Assert.True(result.Success);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
        Assert.NotNull(result.Receipt);
    }

    [Fact]
    public async Task Apply_WhenQueueNameMismatchesPlan_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Accounting PDF",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };
        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Different Queue", plan));

        Assert.Contains("Different Queue", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenCanApplyIsFalse_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Test Queue",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:",
            DriverExists = true,
            PortExists = true,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = true,
            CanApply = false
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Test Queue", plan));

        Assert.Contains("not applicable", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenPlanHasNoUpdateActions_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Test Queue",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:",
            DriverExists = true,
            PortExists = true,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = true,
            CanApply = true,
            PrintProcessor = "winprint",
            DataType = "RAW",
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Printer Queue",
                    SettingName = "Installed Queue",
                    CurrentValue = "Present",
                    TargetValue = "Present",
                    Action = RemediationAction.Preserve
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Test Queue", plan));

        Assert.Contains("no required remediation updates", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenDriverMissingInPlan_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Test Queue",
            DriverName = "Missing Driver",
            PortName = "PORTPROMPT:",
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = false,
            PortExists = true,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = true,
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Printer Queue",
                    SettingName = "Installed Queue",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Test Queue", plan));

        Assert.Contains("driver 'Missing Driver' is not installed", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenPortMissingInPlan_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Test Queue",
            DriverName = "Microsoft Print To PDF",
            PortName = "Missing Port",
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PortExists = false,
            QueueAlreadyExists = false,
            PrintConfigurationResolved = true,
            CanApply = true,
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Printer Queue",
                    SettingName = "Installed Queue",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Test Queue", plan));

        Assert.Contains("port 'Missing Port' does not exist", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenQueueAlreadyExistsInPlan_ThrowsInvalidOperationException()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider();
        var service = new PrinterQueueCreationService(fakeProvider);

        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "Test Queue",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:",
            DriverExists = true,
            PortExists = true,
            QueueAlreadyExists = true,
            PrintConfigurationResolved = true,
            CanApply = true,
            PrintProcessor = "winprint",
            DataType = "RAW",
            PlannedChanges =
            [
                new RemediationPlanItem
                {
                    Layer = "Windows Printer Queue",
                    SettingName = "Installed Queue",
                    CurrentValue = "Absent",
                    TargetValue = "Present",
                    Action = RemediationAction.Update
                }
            ]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApplyPrinterQueueCreationAsync("Test Queue", plan));

        Assert.Contains("target queue already exists", ex.Message);
    }

    [Fact]
    public async Task Apply_WhenProviderReturnsFailure_ReturnsFailedResult()
    {
        var fakeProvider = new FakePrinterQueueCreationProvider
        {
            ApplyFunc = plan => new PrinterQueueCreationApplyResult
            {
                Success = false,
                QueueName = plan.QueueName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = "AddPrinter failed: Win32 error 5 (Access is denied)."
            }
        };
        var service = new PrinterQueueCreationService(fakeProvider);

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "Accounting PDF",
            DriverName = "Microsoft Print To PDF",
            PortName = "PORTPROMPT:"
        };
        var plan = await service.AnalyzePrinterQueueCreationAsync(request);

        var result = await service.ApplyPrinterQueueCreationAsync("Accounting PDF", plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
        Assert.Contains("Access is denied", result.Message);
    }
}
