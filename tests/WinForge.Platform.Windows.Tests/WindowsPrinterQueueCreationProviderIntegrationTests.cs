using WinForge.Core.Printing;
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
    public async Task PlanPrinterQueueCreationAsync_WhenDriverHasNoExistingQueue_ReturnsNonApplicablePlan()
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

        // Find an installed driver that currently has NO queues associated with it
        var orphanDriver = drivers.FirstOrDefault(d => !existingPrinters.Any(p => string.Equals(p.DriverName, d.Name, StringComparison.OrdinalIgnoreCase)));
        if (orphanDriver == null)
        {
            // All drivers on this machine have queues; skip
            return;
        }

        var request = new PrinterQueueCreationRequest
        {
            QueueName = $"WinForge_Orphan_{Guid.NewGuid():N}",
            DriverName = orphanDriver.Name,
            PortName = promptPort.Name
        };

        var plan = await provider.PlanPrinterQueueCreationAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.DriverExists);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.False(plan.CanApply);
        Assert.Contains("no existing printer queue uses this driver as a proven template", plan.Assessment);
    }

    [WindowsIntegrationFact]
    public async Task ApplyPrinterQueueCreationAsync_WhenOptedInAndPdfDriverExistsWithTemplate_SafelyCreatesAndGuaranteesCleanup()
    {
        var provider = new WindowsPrinterQueueCreationProvider();
        var removalProvider = new WindowsPrinterRemovalProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();

        var drivers = await provider.GetInstalledDriversAsync();
        var pdfDriver = drivers.FirstOrDefault(d => string.Equals(d.Name, "Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase));

        var ports = await provider.GetExistingPortsAsync();
        var promptPort = ports.FirstOrDefault(p => string.Equals(p.Name, "PORTPROMPT:", StringComparison.OrdinalIgnoreCase));

        var existingPrinters = await inventoryProvider.GetPrintersAsync();

        if (pdfDriver == null || promptPort == null)
        {
            // Driver or port not available in this test environment; skip mutation
            return;
        }

        bool hasTemplateQueue = existingPrinters.Any(p => string.Equals(p.DriverName, pdfDriver.Name, StringComparison.OrdinalIgnoreCase));
        if (!hasTemplateQueue)
        {
            // No template queue exists for this driver in this test environment; skip mutation safely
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

            if (!applyResult.Success)
            {
                // In non-elevated environments, AddPrinter may fail with Access Denied (Win32 error 5)
                Assert.Contains("Access is denied", applyResult.Message);
                return;
            }

            Assert.True(applyResult.Success);
            Assert.Equal(Core.Remediation.RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.Equal(Core.Remediation.RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);
            Assert.False(applyResult.CanRollback);
            Assert.NotNull(applyResult.Receipt);
        }
        finally
        {
            // Guaranteed explicit test teardown using Safe Remove Printer Queue
            try
            {
                var cleanupPlan = await removalProvider.PlanPrinterRemovalAsync(tempQueueName);
                if (cleanupPlan.CanApply)
                {
                    var removalResult = await removalProvider.ApplyPrinterRemovalAsync(cleanupPlan);
                    Assert.True(removalResult.Success);
                }
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }
}
