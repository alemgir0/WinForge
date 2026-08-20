using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterRemovalServiceTests
{
    private const string TargetPrinter = "Canon MF750C";
    private const string OtherPrinter = "HP OfficeJet Pro 7720";

    [Fact]
    public void Constructor_WhenProviderIsNull_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>("removalProvider", () => new PrinterRemovalService(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnalyzePrinterRemovalAsync_WhenPrinterNameIsNullOrWhiteSpace_ThrowsArgumentException(string? printerName)
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.AnalyzePrinterRemovalAsync(printerName!));
    }

    [Fact]
    public async Task AnalyzePrinterRemovalAsync_WhenNonDefaultAndZeroJobs_ReturnsApplicablePlan()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = await service.AnalyzePrinterRemovalAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.PrinterName);
        Assert.False(plan.IsDefault);
        Assert.Equal(0, plan.ActiveJobCount);
        Assert.True(plan.CanApply);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
        Assert.True(plan.PlannedChanges[0].WillChange);
        Assert.Equal(1, fake.PlanCalls);
    }

    [Fact]
    public async Task AnalyzePrinterRemovalAsync_WhenPrinterIsDefault_ReturnsBlockedPlan()
    {
        var fake = new FakePrinterRemovalProvider
        {
            PlanFunc = name => new PrinterRemovalPlan
            {
                PrinterName = name,
                DriverName = "Canon Generic Driver",
                PortName = "WSD-1",
                IsDefault = true,
                ActiveJobCount = 0,
                CanApply = false,
                Assessment = "This printer is currently the default printer. Set another printer as default before removing it.",
                Warnings = ["Cannot remove the default printer."]
            }
        };

        var service = new PrinterRemovalService(fake);
        var plan = await service.AnalyzePrinterRemovalAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.PrinterName);
        Assert.True(plan.IsDefault);
        Assert.False(plan.CanApply);
        Assert.Contains("default printer", plan.Assessment, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fake.PlanCalls);
    }

    [Fact]
    public async Task AnalyzePrinterRemovalAsync_WhenQueueHasActiveJobs_ReturnsBlockedPlan()
    {
        var fake = new FakePrinterRemovalProvider
        {
            PlanFunc = name => new PrinterRemovalPlan
            {
                PrinterName = name,
                DriverName = "Canon Generic Driver",
                PortName = "WSD-1",
                IsDefault = false,
                ActiveJobCount = 3,
                CanApply = false,
                Assessment = "Queue has 3 active or pending print job(s). All print jobs must be completed before removal.",
                Warnings = ["Cannot remove a queue with active print jobs."]
            }
        };

        var service = new PrinterRemovalService(fake);
        var plan = await service.AnalyzePrinterRemovalAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.PrinterName);
        Assert.Equal(3, plan.ActiveJobCount);
        Assert.False(plan.CanApply);
        Assert.Contains("active or pending print job", plan.Assessment, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fake.PlanCalls);
    }

    [Fact]
    public async Task AnalyzePrinterRemovalAsync_WhenQueueIsMissing_ReturnsNonApplicablePlan()
    {
        var fake = new FakePrinterRemovalProvider
        {
            PlanFunc = name => new PrinterRemovalPlan
            {
                PrinterName = name,
                IsDefault = false,
                ActiveJobCount = 0,
                CanApply = false,
                Assessment = $"Printer '{name}' was not found in Windows Print Spooler.",
                Warnings = ["Queue does not exist or cannot be accessed."]
            }
        };

        var service = new PrinterRemovalService(fake);
        var plan = await service.AnalyzePrinterRemovalAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.PrinterName);
        Assert.False(plan.CanApply);
        Assert.Contains("not found", plan.Assessment, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanIsNull_ThrowsArgumentNullException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        await Assert.ThrowsAsync<ArgumentNullException>("plan", () => service.ApplyPrinterRemovalAsync(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ApplyPrinterRemovalAsync_WhenTargetPrinterIsNullOrWhiteSpace_ThrowsArgumentException(string? printerName)
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.ApplyPrinterRemovalAsync(printerName!, plan));
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanTargetPrinterDiffers_ThrowsInvalidOperationException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = OtherPrinter,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyPrinterRemovalAsync(TargetPrinter, plan));
        Assert.Contains(OtherPrinter, ex.Message);
        Assert.Contains(TargetPrinter, ex.Message);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanCanApplyIsFalse_ThrowsInvalidOperationException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            CanApply = false,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyPrinterRemovalAsync(TargetPrinter, plan));
        Assert.Contains("not applicable", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanContainsNoRequiredUpdateActions_ThrowsInvalidOperationException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Present", Action = RemediationAction.Preserve }]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyPrinterRemovalAsync(TargetPrinter, plan));
        Assert.Contains("no required remediation updates", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanIsMarkedDefault_ThrowsInvalidOperationException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            IsDefault = true,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyPrinterRemovalAsync(TargetPrinter, plan));
        Assert.Contains("default printer", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenPlanHasActiveJobs_ThrowsInvalidOperationException()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            ActiveJobCount = 2,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplyPrinterRemovalAsync(TargetPrinter, plan));
        Assert.Contains("active print job", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplyPrinterRemovalAsync_WhenValidPlan_CallsProviderAndReturnsSuccess()
    {
        var fake = new FakePrinterRemovalProvider();
        var service = new PrinterRemovalService(fake);

        var plan = new PrinterRemovalPlan
        {
            PrinterName = TargetPrinter,
            DriverName = "Canon XPS",
            PortName = "WSD-1",
            IsDefault = false,
            ActiveJobCount = 0,
            CanApply = true,
            PlannedChanges = [new RemediationPlanItem { Layer = "Spooler", SettingName = "Queue", CurrentValue = "Present", TargetValue = "Removed", Action = RemediationAction.Update }]
        };

        var result = await service.ApplyPrinterRemovalAsync(TargetPrinter, plan);

        Assert.True(result.Success);
        Assert.Equal(TargetPrinter, result.PrinterName);
        Assert.NotNull(result.Backup);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.Equal(1, fake.ApplyCalls);
    }
}
