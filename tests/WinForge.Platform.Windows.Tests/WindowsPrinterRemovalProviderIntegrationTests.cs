using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsPrinterRemovalProviderIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task PlanPrinterRemovalAsync_WhenOptedIn_AnalyzesRealPrintersSafelyWithoutDeletion()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var removalProvider = new WindowsPrinterRemovalProvider();

        var printers = await inventoryProvider.GetPrintersAsync();
        if (printers.Count == 0)
        {
            return;
        }

        foreach (var printer in printers)
        {
            var plan = await removalProvider.PlanPrinterRemovalAsync(printer.Name);

            Assert.NotNull(plan);
            Assert.Equal(printer.Name, plan.PrinterName);
            Assert.False(string.IsNullOrWhiteSpace(plan.Assessment));

            if (printer.IsDefault)
            {
                Assert.True(plan.IsDefault);
                Assert.False(plan.CanApply);
                Assert.Contains("default printer", plan.Assessment, StringComparison.OrdinalIgnoreCase);
            }
            else if (printer.JobCount > 0)
            {
                Assert.False(plan.CanApply);
                Assert.Contains("print job", plan.Assessment, StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                Assert.True(plan.CanApply);
                Assert.Single(plan.PlannedChanges);
                Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
                Assert.Contains(plan.Warnings, w => w.Contains("driver and port will be preserved", StringComparison.OrdinalIgnoreCase));
            }
        }
    }
}
