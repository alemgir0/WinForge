using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsPrinterQueueCreationProviderIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task GetInstalledDriversAsync_WhenOptedIn_EnumeratesRealDriversSafely()
    {
        var provider = new WindowsPrinterQueueCreationProvider();

        var drivers = await provider.GetInstalledDriversAsync();

        Assert.NotNull(drivers);
        Assert.All(drivers, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.Name));
        });
    }

    [WindowsIntegrationFact]
    public async Task GetExistingPortsAsync_WhenOptedIn_EnumeratesRealPortsSafely()
    {
        var provider = new WindowsPrinterQueueCreationProvider();

        var ports = await provider.GetExistingPortsAsync();

        Assert.NotNull(ports);
        Assert.All(ports, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Name));
        });
    }

    [WindowsIntegrationFact]
    public async Task PlanPrinterQueueCreationAsync_WhenOptedIn_AnalyzesSafelyWithoutMutation()
    {
        var provider = new WindowsPrinterQueueCreationProvider();

        var request = new PrinterQueueCreationRequest
        {
            QueueName = "WinForge NonExistent Test Queue",
            DriverName = "WinForge_Definitely_NonExistent_Driver_99999",
            PortName = "PORTPROMPT:"
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.False(plan.DriverExists);
        Assert.False(plan.PrintConfigurationResolved);
    }

    [WindowsIntegrationFact]
    public async Task PlanPrinterQueueCreationAsync_WhenDriverHasTemplate_ReturnsApplicablePlanWithConcreteMetadata()
    {
        var provider = new WindowsPrinterQueueCreationProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();

        var drivers = await provider.GetInstalledDriversAsync();
        var existingPrinters = await inventoryProvider.GetPrintersAsync();
        var ports = await provider.GetExistingPortsAsync();

        var promptPort = ports.FirstOrDefault(p => string.Equals(p.Name, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase)) ?? ports.FirstOrDefault();
        if (promptPort == null)
        {
            return;
        }

        // Find an installed driver that currently HAS at least one queue (e.g. Microsoft Print To PDF)
        var templateDriver = drivers.FirstOrDefault(d => existingPrinters.Any(p => string.Equals(p.DriverName, d.Name, StringComparison.OrdinalIgnoreCase)));
        if (templateDriver == null)
        {
            return;
        }

        var request = new PrinterQueueCreationRequest
        {
            QueueName = $"WinForge_Template_{Guid.NewGuid():N}",
            DriverName = templateDriver.Name,
            PortName = promptPort.Name
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.DriverExists);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.True(plan.CanApply);
        Assert.False(string.IsNullOrWhiteSpace(plan.PrintProcessor));
        Assert.False(string.IsNullOrWhiteSpace(plan.DataType));
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, plan.DataTypeResolution);
        Assert.Contains("Ready to create", plan.Assessment);
        Assert.Contains($"print processor '{plan.PrintProcessor}'", plan.PlannedChanges[0].Notes);
    }

    [WindowsIntegrationFact]
    public async Task PlanPrinterQueueCreationAsync_WhenDriverHasZeroQueues_ReturnsApplicablePlanWithWindowsDefaultResolution()
    {
        var provider = new WindowsPrinterQueueCreationProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();

        var drivers = await provider.GetInstalledDriversAsync();
        var existingPrinters = await inventoryProvider.GetPrintersAsync();
        var ports = await provider.GetExistingPortsAsync();

        var promptPort = ports.FirstOrDefault(p => string.Equals(p.Name, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase)) ?? ports.FirstOrDefault();
        if (promptPort == null)
        {
            return;
        }

        // Find an installed driver that currently has NO queues
        var zeroQueueDriver = drivers.FirstOrDefault(d => !existingPrinters.Any(p => string.Equals(p.DriverName, d.Name, StringComparison.OrdinalIgnoreCase)));
        if (zeroQueueDriver == null)
        {
            return;
        }

        var request = new PrinterQueueCreationRequest
        {
            QueueName = $"WinForge_ZeroQ_{Guid.NewGuid():N}",
            DriverName = zeroQueueDriver.Name,
            PortName = promptPort.Name
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.DriverExists);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.True(plan.CanApply);
        Assert.False(string.IsNullOrWhiteSpace(plan.PrintProcessor));
        Assert.Equal(PrinterQueueDataTypeResolution.WindowsDefault, plan.DataTypeResolution);
        Assert.Contains("Ready to create", plan.Assessment);
        Assert.Contains("with data type resolved by Windows Print Spooler defaults", plan.PlannedChanges[0].Notes);
    }

    [Fact]
    public void ResolvePrintProcessorAndDataType_WhenDriverNameEmpty_ReturnsUnresolved()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType("  ");

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("cannot be empty", notes);
    }

    [Fact]
    public void ResolvePrintProcessorAndDataType_WhenDriverNotInstalled_ReturnsUnresolved()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType("Definitely_NonExistent_Driver_XYZ");

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("not installed locally", notes);
    }

    [WindowsMutatingIntegrationFact]
    public async Task ApplyPrinterQueueCreationAsync_WhenOptedInAndPdfDriverExistsWithTemplate_SafelyCreatesAndGuaranteesCleanup()
    {
        var provider = new WindowsPrinterQueueCreationProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();

        var drivers = await provider.GetInstalledDriversAsync();
        var pdfDriver = drivers.FirstOrDefault(d => string.Equals(d.Name, "Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase));

        var ports = await provider.GetExistingPortsAsync();
        var promptPort = ports.FirstOrDefault(p => string.Equals(p.Name, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase));

        var existingPrinters = await inventoryProvider.GetPrintersAsync();

        if (pdfDriver == null || promptPort == null)
        {
            return;
        }

        bool hasTemplateQueue = existingPrinters.Any(p => string.Equals(p.DriverName, pdfDriver.Name, StringComparison.OrdinalIgnoreCase));
        if (!hasTemplateQueue)
        {
            return;
        }

        string tempQueueName = $"WinForge_Test_{Guid.NewGuid():N}";
        var request = new PrinterQueueCreationRequest
        {
            QueueName = tempQueueName,
            DriverName = pdfDriver.Name,
            PortName = promptPort.Name
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);
        Assert.True(plan.CanApply, $"Plan for '{tempQueueName}' should be applicable.");
        Assert.True(plan.PrintConfigurationResolved);
        Assert.False(string.IsNullOrWhiteSpace(plan.PrintProcessor));
        Assert.False(string.IsNullOrWhiteSpace(plan.DataType));

        try
        {
            var applyResult = await provider.ApplyPrinterQueueCreationAsync(plan);

            Assert.True(applyResult.Success, applyResult.Message);
            Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);
            Assert.False(applyResult.CanRollback);
            Assert.NotNull(applyResult.Receipt);
            Assert.Equal(plan.PrintProcessor, applyResult.Receipt.PrintProcessor);
            Assert.Equal(plan.DataType, applyResult.Receipt.DataType);
        }
        finally
        {
            await WindowsTestCleanupHelper.EnsurePrinterQueueDeletedAsync(tempQueueName);
        }
    }

    [WindowsMutatingZeroQueueDriverIntegrationFact]
    public async Task ApplyPrinterQueueCreationAsync_WhenOptedInAndDriverHasNoQueueAndValidMetadata_SafelyCreatesAndGuaranteesCleanup()
    {
        var provider = new WindowsPrinterQueueCreationProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();

        var drivers = await provider.GetInstalledDriversAsync();
        var existingPrinters = await inventoryProvider.GetPrintersAsync();
        var ports = await provider.GetExistingPortsAsync();

        var promptPort = ports.FirstOrDefault(p => string.Equals(p.Name, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase)) ?? ports.FirstOrDefault();
        Assert.NotNull(promptPort);

        // Find an installed driver that currently has NO queues and has valid metadata
        var eligibleDriver = drivers.FirstOrDefault(d =>
        {
            bool hasQueues = existingPrinters.Any(p => string.Equals(p.DriverName, d.Name, StringComparison.OrdinalIgnoreCase));
            if (hasQueues) return false;
            var resolution = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataType(d.Name);
            return resolution.Resolved;
        });

        Assert.NotNull(eligibleDriver);

        string tempQueueName = $"WinForge_NoTmpl_{Guid.NewGuid():N}";
        var request = new PrinterQueueCreationRequest
        {
            QueueName = tempQueueName,
            DriverName = eligibleDriver.Name,
            PortName = promptPort.Name
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);
        Assert.True(plan.CanApply, $"Plan for '{tempQueueName}' should be applicable.");
        Assert.True(plan.PrintConfigurationResolved);
        Assert.False(string.IsNullOrWhiteSpace(plan.PrintProcessor));

        try
        {
            var applyResult = await provider.ApplyPrinterQueueCreationAsync(plan);

            Assert.True(applyResult.Success, applyResult.Message);
            Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);
            Assert.False(applyResult.CanRollback);
            Assert.NotNull(applyResult.Receipt);

            Assert.Equal(plan.PrintProcessor, applyResult.Receipt.PrintProcessor);
            Assert.False(string.IsNullOrWhiteSpace(applyResult.Receipt.DataType));
            if (plan.DataTypeResolution == PrinterQueueDataTypeResolution.Explicit)
            {
                Assert.Equal(plan.DataType, applyResult.Receipt.DataType);
            }
            else
            {
                Assert.NotEqual("Windows default (resolved during creation)", applyResult.Receipt.DataType);
            }
        }
        finally
        {
            await WindowsTestCleanupHelper.EnsurePrinterQueueDeletedAsync(tempQueueName);
        }
    }
}
