using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class DefaultPrinterRemediationServiceTests
{
    private const string TargetPrinter = "Canon MF750C";
    private const string OtherPrinter = "HP OfficeJet Pro 7720";

    [Fact]
    public void Constructor_WhenProviderIsNull_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>("remediationProvider", () => new DefaultPrinterRemediationService(null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnalyzeSetDefaultAsync_WhenPrinterNameIsNullOrWhiteSpace_ThrowsArgumentException(string? printerName)
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => service.AnalyzeSetDefaultAsync(printerName!));
    }

    [Fact]
    public async Task AnalyzeSetDefaultAsync_WhenSelectedPrinterIsAlreadyDefault_ReturnsNoOpPlanWithPreserveAction()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            PlanFunc = name => new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = name,
                CurrentDefaultPrinterName = name,
                IsAlreadyDefault = true,
                CanApply = false,
                PlannedChanges = new List<RemediationPlanItem>
                {
                    new()
                    {
                        Layer = "Windows Spooler",
                        SettingName = "Default Printer",
                        CurrentValue = name,
                        TargetValue = name,
                        Action = RemediationAction.Preserve,
                        Notes = "Selected printer is already the Windows default printer."
                    }
                },
                Assessment = $"'{name}' is already the default printer. No changes required."
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var plan = await service.AnalyzeSetDefaultAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.TargetPrinterName);
        Assert.True(plan.IsAlreadyDefault);
        Assert.False(plan.CanApply);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(RemediationAction.Preserve, plan.PlannedChanges[0].Action);
        Assert.False(plan.PlannedChanges[0].WillChange);
        Assert.Equal(1, fake.PlanCalls);
    }

    [Fact]
    public async Task AnalyzeSetDefaultAsync_WhenDifferentDefaultPrinterConfigured_ReturnsUpdatePlanWithCanApplyTrue()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            PlanFunc = name => new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = name,
                CurrentDefaultPrinterName = OtherPrinter,
                IsAlreadyDefault = false,
                CanApply = true,
                PlannedChanges = new List<RemediationPlanItem>
                {
                    new()
                    {
                        Layer = "Windows Spooler",
                        SettingName = "Default Printer",
                        CurrentValue = OtherPrinter,
                        TargetValue = name,
                        Action = RemediationAction.Update,
                        Notes = $"Change default printer from '{OtherPrinter}' to '{name}'."
                    }
                },
                Assessment = $"Set '{name}' as the Windows default printer (current: '{OtherPrinter}')."
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var plan = await service.AnalyzeSetDefaultAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.TargetPrinterName);
        Assert.Equal(OtherPrinter, plan.CurrentDefaultPrinterName);
        Assert.False(plan.IsAlreadyDefault);
        Assert.True(plan.CanApply);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
        Assert.True(plan.PlannedChanges[0].WillChange);
    }

    [Fact]
    public async Task AnalyzeSetDefaultAsync_WhenNoCurrentDefaultConfigured_ReturnsUpdatePlanWithWarning()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            PlanFunc = name => new DefaultPrinterRemediationPlan
            {
                TargetPrinterName = name,
                CurrentDefaultPrinterName = null,
                IsAlreadyDefault = false,
                CanApply = true,
                PlannedChanges = new List<RemediationPlanItem>
                {
                    new()
                    {
                        Layer = "Windows Spooler",
                        SettingName = "Default Printer",
                        CurrentValue = "(None)",
                        TargetValue = name,
                        Action = RemediationAction.Update,
                        Notes = "No default printer is currently configured. Setting selected printer as default."
                    }
                },
                Assessment = $"Set '{name}' as the Windows default printer (no default currently configured).",
                Warnings = new List<string> { "No previous default printer exists; rollback will not be available." }
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var plan = await service.AnalyzeSetDefaultAsync(TargetPrinter);

        Assert.Equal(TargetPrinter, plan.TargetPrinterName);
        Assert.Null(plan.CurrentDefaultPrinterName);
        Assert.True(plan.CanApply);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(RemediationAction.Update, plan.PlannedChanges[0].Action);
        Assert.NotEmpty(plan.Warnings);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenPlanMatchesPrinterAndIsApplicable_AppliesSuccessfully()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = TargetPrinter,
            CurrentDefaultPrinterName = OtherPrinter,
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new()
                {
                    Layer = "Windows Spooler",
                    SettingName = "Default Printer",
                    CurrentValue = OtherPrinter,
                    TargetValue = TargetPrinter,
                    Action = RemediationAction.Update
                }
            }
        };

        var result = await service.ApplySetDefaultFixAsync(TargetPrinter, plan);

        Assert.True(result.Success);
        Assert.Equal(TargetPrinter, result.TargetPrinterName);
        Assert.Equal(OtherPrinter, result.PreviousDefaultPrinterName);
        Assert.Equal(TargetPrinter, result.ActiveDefaultPrinterName);
        Assert.NotNull(result.Backup);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Available, result.RollbackStatus);
        Assert.True(result.CanRollback);
        Assert.Equal(1, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenPlanBelongsToDifferentPrinter_ThrowsInvalidOperationException()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = "Wrong Printer",
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new() { Layer = "Windows Spooler", SettingName = "Default Printer", CurrentValue = "A", TargetValue = "Wrong Printer", Action = RemediationAction.Update }
            }
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplySetDefaultFixAsync(TargetPrinter, plan));
        Assert.Contains("Wrong Printer", ex.Message);
        Assert.Contains(TargetPrinter, ex.Message);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenPlanCanApplyIsFalse_ThrowsInvalidOperationException()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = TargetPrinter,
            CanApply = false,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new() { Layer = "Windows Spooler", SettingName = "Default Printer", CurrentValue = TargetPrinter, TargetValue = TargetPrinter, Action = RemediationAction.Preserve }
            }
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplySetDefaultFixAsync(TargetPrinter, plan));
        Assert.Contains("CanApply is false", ex.Message);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenPlanContainsNoRequiredUpdates_ThrowsInvalidOperationException()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = TargetPrinter,
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new() { Layer = "Windows Spooler", SettingName = "Default Printer", CurrentValue = TargetPrinter, TargetValue = TargetPrinter, Action = RemediationAction.Preserve }
            }
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApplySetDefaultFixAsync(TargetPrinter, plan));
        Assert.Contains("no required remediation updates", ex.Message);
        Assert.Equal(0, fake.ApplyCalls);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenApiMutationFails_ReturnsFailureResult()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            ApplyFunc = p => new DefaultPrinterApplyResult
            {
                Success = false,
                TargetPrinterName = p.TargetPrinterName,
                PreviousDefaultPrinterName = p.CurrentDefaultPrinterName,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                Message = "Failed to set default printer: Win32 error 5."
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = TargetPrinter,
            CurrentDefaultPrinterName = OtherPrinter,
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new() { Layer = "Windows Spooler", SettingName = "Default Printer", CurrentValue = OtherPrinter, TargetValue = TargetPrinter, Action = RemediationAction.Update }
            }
        };

        var result = await service.ApplySetDefaultFixAsync(TargetPrinter, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
    }

    [Fact]
    public async Task ApplySetDefaultFixAsync_WhenVerificationMismatches_ReturnsVerificationFailedResult()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            ApplyFunc = p => new DefaultPrinterApplyResult
            {
                Success = false,
                TargetPrinterName = p.TargetPrinterName,
                PreviousDefaultPrinterName = p.CurrentDefaultPrinterName,
                ActiveDefaultPrinterName = OtherPrinter,
                Backup = null,
                VerificationStatus = RemediationVerificationStatus.Failed,
                RollbackStatus = RemediationRollbackStatus.Unavailable,
                VerificationDetails = new List<RemediationPlanItem>
                {
                    new()
                    {
                        Layer = "Windows Spooler",
                        SettingName = "Default Printer",
                        CurrentValue = OtherPrinter,
                        TargetValue = p.TargetPrinterName,
                        Action = RemediationAction.Update,
                        Notes = "Verification mismatch: active default does not match target."
                    }
                },
                Message = $"Verification failed: active default is '{OtherPrinter}', expected '{p.TargetPrinterName}'."
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var plan = new DefaultPrinterRemediationPlan
        {
            TargetPrinterName = TargetPrinter,
            CurrentDefaultPrinterName = OtherPrinter,
            CanApply = true,
            PlannedChanges = new List<RemediationPlanItem>
            {
                new() { Layer = "Windows Spooler", SettingName = "Default Printer", CurrentValue = OtherPrinter, TargetValue = TargetPrinter, Action = RemediationAction.Update }
            }
        };

        var result = await service.ApplySetDefaultFixAsync(TargetPrinter, plan);

        Assert.False(result.Success);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.Single(result.VerificationDetails);
    }

    [Fact]
    public async Task RollbackSetDefaultFixAsync_WhenBackupIsValid_RestoresPreviousDefaultSuccessfully()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = TargetPrinter,
            PreviousDefaultPrinterName = OtherPrinter
        };

        var result = await service.RollbackSetDefaultFixAsync(TargetPrinter, backup);

        Assert.True(result.Success);
        Assert.Equal(TargetPrinter, result.TargetPrinterName);
        Assert.Equal(OtherPrinter, result.RestoredPrinterName);
        Assert.Equal(OtherPrinter, result.ActiveDefaultPrinterName);
        Assert.Equal(RemediationRollbackStatus.Succeeded, result.RollbackStatus);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(1, fake.RollbackCalls);
    }

    [Fact]
    public async Task RollbackSetDefaultFixAsync_WhenBackupBelongsToDifferentPrinter_ThrowsInvalidOperationException()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = "Wrong Printer",
            PreviousDefaultPrinterName = OtherPrinter
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RollbackSetDefaultFixAsync(TargetPrinter, backup));
        Assert.Contains("Wrong Printer", ex.Message);
        Assert.Contains(TargetPrinter, ex.Message);
        Assert.Equal(0, fake.RollbackCalls);
    }

    [Fact]
    public async Task RollbackSetDefaultFixAsync_WhenBackupHasNoPreviousDefault_ThrowsInvalidOperationException()
    {
        var fake = new FakeDefaultPrinterRemediationProvider();
        var service = new DefaultPrinterRemediationService(fake);

        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = TargetPrinter,
            PreviousDefaultPrinterName = null
        };

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RollbackSetDefaultFixAsync(TargetPrinter, backup));
        Assert.Contains("no previous default printer exists in backup", ex.Message);
        Assert.Equal(0, fake.RollbackCalls);
    }

    [Fact]
    public async Task RollbackSetDefaultFixAsync_WhenRollbackVerificationMismatches_ReturnsFailedResult()
    {
        var fake = new FakeDefaultPrinterRemediationProvider
        {
            RollbackFunc = b => new DefaultPrinterRollbackResult
            {
                Success = false,
                TargetPrinterName = b.TargetPrinterName,
                RestoredPrinterName = b.PreviousDefaultPrinterName,
                ActiveDefaultPrinterName = TargetPrinter,
                RollbackStatus = RemediationRollbackStatus.Failed,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Rollback verification failed: active default is '{TargetPrinter}', expected '{b.PreviousDefaultPrinterName}'."
            }
        };

        var service = new DefaultPrinterRemediationService(fake);
        var backup = new DefaultPrinterRemediationBackup
        {
            TargetPrinterName = TargetPrinter,
            PreviousDefaultPrinterName = OtherPrinter
        };

        var result = await service.RollbackSetDefaultFixAsync(TargetPrinter, backup);

        Assert.False(result.Success);
        Assert.Equal(RemediationRollbackStatus.Failed, result.RollbackStatus);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
    }
}
