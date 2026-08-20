using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsDefaultPrinterRemediationProviderIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task PlanSetDefaultAsync_WhenOptedIn_AnalyzesRealDefaultPrinterSafely()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var remediationProvider = new WindowsDefaultPrinterRemediationProvider();

        var printers = await inventoryProvider.GetPrintersAsync();
        if (printers.Count == 0)
        {
            return;
        }

        var firstPrinter = printers[0];
        var plan = await remediationProvider.PlanSetDefaultAsync(firstPrinter.Name);

        Assert.NotNull(plan);
        Assert.Equal(firstPrinter.Name, plan.TargetPrinterName);
        Assert.NotEmpty(plan.PlannedChanges);
        Assert.False(string.IsNullOrWhiteSpace(plan.Assessment));

        if (firstPrinter.IsDefault)
        {
            Assert.True(plan.IsAlreadyDefault);
            Assert.False(plan.CanApply);
            Assert.Equal(RemediationAction.Preserve, plan.PlannedChanges[0].Action);
        }
        else
        {
            Assert.False(plan.IsAlreadyDefault);
            Assert.True(plan.CanApply);
            Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
        }
    }

    [WindowsIntegrationFact]
    public async Task ApplyAndRollbackSetDefaultAsync_WhenOptedInAndMultiplePrintersExist_SafelyMutatesAndGuaranteesRestoration()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var remediationProvider = new WindowsDefaultPrinterRemediationProvider();

        var printers = await inventoryProvider.GetPrintersAsync();
        var originalDefault = printers.FirstOrDefault(p => p.IsDefault);

        // Safe precondition: Need a known original default and at least one alternate printer to safely test mutation and rollback
        if (originalDefault == null || printers.Count < 2)
        {
            return;
        }

        var candidatePrinter = printers.FirstOrDefault(p => !p.IsDefault);
        if (candidatePrinter == null)
        {
            return;
        }

        var plan = await remediationProvider.PlanSetDefaultAsync(candidatePrinter.Name);
        Assert.True(plan.CanApply);

        DefaultPrinterApplyResult? applyResult = null;
        try
        {
            applyResult = await remediationProvider.ApplySetDefaultAsync(plan);

            Assert.True(applyResult.Success);
            Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.Equal(candidatePrinter.Name, applyResult.ActiveDefaultPrinterName);
            Assert.NotNull(applyResult.Backup);
            Assert.Equal(originalDefault.Name, applyResult.Backup.PreviousDefaultPrinterName);
        }
        finally
        {
            // Guaranteed restoration
            if (applyResult?.Backup != null && !string.IsNullOrWhiteSpace(applyResult.Backup.PreviousDefaultPrinterName))
            {
                var rollbackResult = await remediationProvider.RollbackSetDefaultAsync(applyResult.Backup);
                Assert.True(rollbackResult.Success);
                Assert.Equal(RemediationRollbackStatus.Succeeded, rollbackResult.RollbackStatus);
                Assert.Equal(RemediationVerificationStatus.Succeeded, rollbackResult.VerificationStatus);
                Assert.Equal(originalDefault.Name, rollbackResult.ActiveDefaultPrinterName);
            }
        }
    }
}
