using WinForge.Core.Printing;
using WinForge.Modules.Printers.Tests.Fakes;
using Xunit;

namespace WinForge.Modules.Printers.Tests;

public sealed class PrinterA4RemediationServiceTests
{
    private const string TestPrinter = "Canon MF750C II Series";

    [Fact]
    public async Task AnalyzeA4Defaults_WhenAlreadyA4_ProducesNoOpPlanWithCanApplyFalse()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = true,
                CanApply = false,
                DetectedPaperSize = "A4 (210 × 297 mm)",
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new()
                    {
                        Layer = "User Printing Preferences (DEVMODE)",
                        SettingName = "Paper Size",
                        CurrentValue = "A4 (210 × 297 mm)",
                        TargetValue = "A4 (210 × 297 mm)",
                        WillChange = false,
                        Notes = "Already A4 in DEVMODE."
                    }
                },
                Summary = "Printing preferences are already configured for A4. No modification is necessary."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.True(plan.IsAlreadyA4);
        Assert.False(plan.CanApply);
        Assert.All(plan.PlannedChanges, item => Assert.False(item.WillChange));
        Assert.Contains("already configured for A4", plan.Summary);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_WhenLetter_ProducesRemediationPlanWithCanApplyTrue()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = false,
                CanApply = true,
                DetectedPaperSize = "Letter (8.5 × 11 in)",
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new()
                    {
                        Layer = "User Printing Preferences (DEVMODE)",
                        SettingName = "Paper Size",
                        CurrentValue = "Letter (8.5 × 11 in)",
                        TargetValue = "A4 (210 × 297 mm)",
                        WillChange = true,
                        Notes = "Will update per-user default paper size to A4."
                    }
                },
                Summary = "Remediation will update default paper size from Letter to A4."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.False(plan.IsAlreadyA4);
        Assert.True(plan.CanApply);
        Assert.Equal("Letter (8.5 × 11 in)", plan.DetectedPaperSize);
        var paperChange = Assert.Single(plan.PlannedChanges, p => p.SettingName == "Paper Size");
        Assert.True(paperChange.WillChange);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_WhenA4Unsupported_ProducesCannotApplyPlan()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = false,
                IsAlreadyA4 = false,
                CanApply = false,
                DetectedPaperSize = "Custom",
                PlannedChanges = Array.Empty<A4SettingPlanItem>(),
                Summary = "Driver does not report support for A4 paper size in DeviceCapabilities."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.False(plan.IsA4Supported);
        Assert.False(plan.CanApply);
        Assert.Contains("does not report support for A4", plan.Summary);
    }

    [Fact]
    public async Task ApplyA4DefaultsFix_WhenSuccessful_CapturesBackupAndVerifies()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            ApplyFunc = plan => new A4RemediationApplyResult
            {
                Success = true,
                PrinterName = plan.PrinterName,
                AppliedLayers = new[] { "User Printing Preferences (DEVMODE)", "User PrintTicket" },
                IsVerified = true,
                Backup = new A4RemediationBackup
                {
                    PrinterName = plan.PrinterName,
                    PreviousPaperSummary = plan.DetectedPaperSize,
                    PreviousDevModeBytes = new byte[] { 0xAA, 0xBB },
                    PreviousUserPrintTicketXml = "<PrintTicket />"
                },
                Message = "A4 printing defaults successfully applied and verified across active printing layers."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = new A4RemediationPlan
        {
            PrinterName = TestPrinter,
            IsA4Supported = true,
            CanApply = true,
            DetectedPaperSize = "Letter (8.5 × 11 in)"
        };

        var result = await service.ApplyA4DefaultsFixAsync(plan);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.True(result.IsVerified);
        Assert.True(result.CanRollback);
        Assert.NotNull(result.Backup);
        Assert.NotNull(result.Backup.PreviousDevModeBytes);
        Assert.Equal(2, result.AppliedLayers.Count);
    }

    [Fact]
    public async Task ApplyA4DefaultsFix_WhenVerificationFails_ReportsFailureOrPartialStatus()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            ApplyFunc = plan => new A4RemediationApplyResult
            {
                Success = true,
                PrinterName = plan.PrinterName,
                AppliedLayers = new[] { "User Printing Preferences (DEVMODE)" },
                FailedLayers = new[] { "User PrintTicket update error" },
                IsVerified = false,
                Backup = new A4RemediationBackup
                {
                    PrinterName = plan.PrinterName,
                    PreviousPaperSummary = plan.DetectedPaperSize,
                    PreviousDevModeBytes = new byte[] { 0x01 }
                },
                Message = "A4 settings applied, but post-change verification detected some layers did not report A4."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = new A4RemediationPlan
        {
            PrinterName = TestPrinter,
            IsA4Supported = true,
            CanApply = true,
            DetectedPaperSize = "Letter"
        };

        var result = await service.ApplyA4DefaultsFixAsync(plan);

        Assert.NotNull(result);
        Assert.False(result.IsVerified);
        Assert.Contains("verification detected some layers did not report A4", result.Message);
    }

    [Fact]
    public async Task RollbackA4DefaultsFix_WhenSuccessful_RestoresPreChangeStateAndVerifies()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            RollbackFunc = backup => new A4RemediationRollbackResult
            {
                Success = true,
                PrinterName = backup.PrinterName,
                RestoredLayers = new[] { "User Printing Preferences (DEVMODE)", "User PrintTicket" },
                IsVerified = true,
                Message = $"Previous printing configuration ({backup.PreviousPaperSummary}) successfully restored."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var backup = new A4RemediationBackup
        {
            PrinterName = TestPrinter,
            PreviousPaperSummary = "Letter (8.5 × 11 in)",
            PreviousDevModeBytes = new byte[] { 0x12, 0x34 }
        };

        var result = await service.RollbackA4DefaultsFixAsync(backup);

        Assert.NotNull(result);
        Assert.True(result.Success);
        Assert.True(result.IsVerified);
        Assert.Contains("Letter (8.5 × 11 in)", result.Message);
        Assert.Equal(2, result.RestoredLayers.Count);
    }

    [Fact]
    public async Task RollbackA4DefaultsFix_WhenVerificationFails_ReportsRollbackError()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            RollbackFunc = backup => new A4RemediationRollbackResult
            {
                Success = false,
                PrinterName = backup.PrinterName,
                RestoredLayers = Array.Empty<string>(),
                FailedLayers = new[] { "SetPrinter Level 9 restore failed with Win32 error 5." },
                IsVerified = false,
                Message = "Rollback encountered errors: SetPrinter Level 9 restore failed with Win32 error 5."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var backup = new A4RemediationBackup
        {
            PrinterName = TestPrinter,
            PreviousPaperSummary = "Letter",
            PreviousDevModeBytes = new byte[] { 0x01 }
        };

        var result = await service.RollbackA4DefaultsFixAsync(backup);

        Assert.NotNull(result);
        Assert.False(result.Success);
        Assert.False(result.IsVerified);
        Assert.Contains("Rollback encountered errors", result.Message);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_PreservesUnrelatedSettings()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = false,
                CanApply = true,
                DetectedPaperSize = "Letter (8.5 × 11 in)",
                DetectedInputSource = "Cassette 1",
                DetectedMediaType = "Auto",
                DetectedDuplex = "Two-sided (Vertical)",
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new() { Layer = "DEVMODE", SettingName = "Paper Size", CurrentValue = "Letter", TargetValue = "A4", WillChange = true },
                    new() { Layer = "DEVMODE", SettingName = "DefaultSource", CurrentValue = "Cassette 1", TargetValue = "Cassette 1 (Preserved)", WillChange = false, Notes = "Preserved" },
                    new() { Layer = "DEVMODE", SettingName = "MediaType", CurrentValue = "Auto", TargetValue = "Auto (Preserved)", WillChange = false, Notes = "Preserved" },
                    new() { Layer = "DEVMODE", SettingName = "Duplex", CurrentValue = "Vertical", TargetValue = "Vertical (Preserved)", WillChange = false, Notes = "Preserved" }
                }
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        var tray = Assert.Single(plan.PlannedChanges, p => p.SettingName == "DefaultSource");
        Assert.False(tray.WillChange);
        Assert.Contains("Preserved", tray.TargetValue);

        var media = Assert.Single(plan.PlannedChanges, p => p.SettingName == "MediaType");
        Assert.False(media.WillChange);
        Assert.Contains("Preserved", media.TargetValue);

        var duplex = Assert.Single(plan.PlannedChanges, p => p.SettingName == "Duplex");
        Assert.False(duplex.WillChange);
        Assert.Contains("Preserved", duplex.TargetValue);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_WhenUserAlreadyA4AndQueueDefaultLetter_ProducesNonContradictoryPlanWithCanApplyFalse()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = true,
                CanApply = false,
                DetectedPaperSize = "A4 (210 × 297 mm)",
                DetectedPaperCode = 9,
                DetectedInputSource = "Automatically Select",
                DetectedInputSourceCode = 15,
                DetectedMediaType = "Auto (Driver ID 257)",
                DetectedMediaTypeCode = 257,
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new()
                    {
                        Layer = "User Printing Preferences (DEVMODE)",
                        SettingName = "Paper Size",
                        CurrentValue = "A4 (210 × 297 mm)",
                        TargetValue = "A4 (210 × 297 mm)",
                        WillChange = false,
                        ActionLabel = "Preserve",
                        Notes = "Already A4 in DEVMODE."
                    },
                    new()
                    {
                        Layer = "User PrintTicket",
                        SettingName = "PageMediaSize",
                        CurrentValue = "ISOA4",
                        TargetValue = "ISOA4 (210 × 297 mm)",
                        WillChange = false,
                        ActionLabel = "Preserve",
                        Notes = "Already ISOA4 in UserPrintTicket."
                    },
                    new()
                    {
                        Layer = "Queue Default PrintTicket",
                        SettingName = "PageMediaSize",
                        CurrentValue = "NorthAmericaLetter",
                        TargetValue = "ISOA4 (Optional / Admin)",
                        WillChange = true,
                        ActionLabel = "Optional",
                        Notes = "Queue default update is optional and attempted opportunistically when permissions allow."
                    }
                },
                Summary = "Current-user printing preferences are already configured for A4. No per-user modification is necessary. The queue-wide default remains 'NorthAmericaLetter' and can be updated separately when permissions allow."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.True(plan.IsAlreadyA4);
        Assert.False(plan.CanApply); // User cannot apply because user settings are already A4
        Assert.Contains("No per-user modification is necessary", plan.Summary);
        Assert.Contains("queue-wide default remains 'NorthAmericaLetter'", plan.Summary);

        var queueItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "Queue Default PrintTicket");
        Assert.Equal("Optional", queueItem.ActionLabel);
        Assert.Contains("optional", queueItem.Notes, StringComparison.OrdinalIgnoreCase);

        var userDevModeItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "User Printing Preferences (DEVMODE)");
        Assert.Equal("Preserve", userDevModeItem.ActionLabel);

        var userTicketItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "User PrintTicket");
        Assert.Equal("Preserve", userTicketItem.ActionLabel);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_WhenLetterUserDefaults_ProducesApplicablePlanWithUpdateAndOptionalActions()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = false,
                CanApply = true,
                DetectedPaperSize = "Letter (8.5 × 11 in)",
                DetectedPaperCode = 1,
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new()
                    {
                        Layer = "User Printing Preferences (DEVMODE)",
                        SettingName = "Paper Size",
                        CurrentValue = "Letter (8.5 × 11 in)",
                        TargetValue = "A4 (210 × 297 mm)",
                        WillChange = true,
                        ActionLabel = "Update",
                        Notes = "Will update per-user default paper size to A4."
                    },
                    new()
                    {
                        Layer = "User PrintTicket",
                        SettingName = "PageMediaSize",
                        CurrentValue = "NorthAmericaLetter",
                        TargetValue = "ISOA4 (210 × 297 mm)",
                        WillChange = true,
                        ActionLabel = "Update",
                        Notes = "Will update UserPrintTicket to ISOA4."
                    },
                    new()
                    {
                        Layer = "Queue Default PrintTicket",
                        SettingName = "PageMediaSize",
                        CurrentValue = "NorthAmericaLetter",
                        TargetValue = "ISOA4 (Optional / Admin)",
                        WillChange = true,
                        ActionLabel = "Optional",
                        Notes = "Queue default update is optional and attempted opportunistically when permissions allow."
                    }
                },
                Summary = "Remediation will update default paper size from 'Letter (8.5 × 11 in)' to 'A4 (210 × 297 mm)' across User DEVMODE and PrintTicket layers while preserving all tray, media, and duplex settings."
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.False(plan.IsAlreadyA4);
        Assert.True(plan.CanApply);

        var devModeItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "User Printing Preferences (DEVMODE)");
        Assert.Equal("Update", devModeItem.ActionLabel);

        var userTicketItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "User PrintTicket");
        Assert.Equal("Update", userTicketItem.ActionLabel);

        var queueItem = Assert.Single(plan.PlannedChanges, p => p.Layer == "Queue Default PrintTicket");
        Assert.Equal("Optional", queueItem.ActionLabel);
    }

    [Fact]
    public async Task AnalyzeA4Defaults_WithDriverResolvedCapabilities_PreservesRawCodesAndFormatsDiagnosticNames()
    {
        var provider = new FakePrinterA4RemediationProvider
        {
            PlanFunc = name => new A4RemediationPlan
            {
                PrinterName = name,
                IsA4Supported = true,
                IsAlreadyA4 = false,
                CanApply = true,
                DetectedPaperSize = "Letter (8.5 × 11 in)",
                DetectedPaperCode = 1,
                DetectedInputSource = "Automatically Select",
                DetectedInputSourceCode = 15,
                DetectedMediaType = "Auto (Driver ID 257)",
                DetectedMediaTypeCode = 257,
                PlannedChanges = new List<A4SettingPlanItem>
                {
                    new()
                    {
                        Layer = "DEVMODE Input Source / Tray",
                        SettingName = "DefaultSource",
                        CurrentValue = "Automatically Select",
                        TargetValue = "Automatically Select (Preserved)",
                        WillChange = false,
                        ActionLabel = "Preserve"
                    },
                    new()
                    {
                        Layer = "DEVMODE Media Type",
                        SettingName = "MediaType",
                        CurrentValue = "Auto (Driver ID 257)",
                        TargetValue = "Auto (Driver ID 257) (Preserved)",
                        WillChange = false,
                        ActionLabel = "Preserve"
                    }
                }
            }
        };

        var service = new PrinterA4RemediationService(provider);
        var plan = await service.AnalyzeA4DefaultsAsync(TestPrinter);

        Assert.NotNull(plan);
        Assert.Equal((short)1, plan.DetectedPaperCode);
        Assert.Equal((short)15, plan.DetectedInputSourceCode);
        Assert.Equal(257u, plan.DetectedMediaTypeCode);
        Assert.Equal("Automatically Select", plan.DetectedInputSource);
        Assert.Equal("Auto (Driver ID 257)", plan.DetectedMediaType);
    }
}
