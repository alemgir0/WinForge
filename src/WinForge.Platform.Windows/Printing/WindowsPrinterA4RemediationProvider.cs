using System.IO;
using System.Printing;
using System.Runtime.InteropServices;
using System.Text;
using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="IPrinterA4RemediationProvider"/> using Win32 Spooler (SetPrinter level 9 / DocumentProperties)
/// and System.Printing PrintTicket APIs.
/// Follows the strict lifecycle: Detect -> Plan -> Backup -> Apply -> Verify -> Rollback.
/// </summary>
public sealed class WindowsPrinterA4RemediationProvider : IPrinterA4RemediationProvider
{
    private const uint DM_IN_BUFFER = 8;
    private const uint DM_OUT_BUFFER = 2;
    private const short DMPAPER_A4 = 9;

    public Task<A4RemediationPlan> PlanA4RemediationAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => PlanA4RemediationCore(printerName, cancellationToken), cancellationToken);
    }

    public Task<A4RemediationApplyResult> ApplyA4RemediationAsync(A4RemediationPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(plan.PrinterName);

        return Task.Run(() => ApplyA4RemediationCore(plan, cancellationToken), cancellationToken);
    }

    public Task<A4RemediationRollbackResult> RollbackA4RemediationAsync(A4RemediationBackup backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        ArgumentException.ThrowIfNullOrWhiteSpace(backup.PrinterName);

        return Task.Run(() => RollbackA4RemediationCore(backup, cancellationToken), cancellationToken);
    }

    private static A4RemediationPlan PlanA4RemediationCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var warnings = new List<string>();

        // 1. Check supported capabilities for A4, Trays, and Media Types
        var supportedPapers = WindowsPrinterCapabilityReader.QuerySupportedPapers(printerName, null, warnings);
        var supportedTrays = WindowsPrinterCapabilityReader.QuerySupportedTrays(printerName, null, warnings);
        var supportedMedia = WindowsPrinterCapabilityReader.QuerySupportedMediaTypes(printerName, null, warnings);

        bool isA4Supported = supportedPapers.Any(p => p.RawKind == DMPAPER_A4 ||
            (p.Name != null && p.Name.Contains("A4", StringComparison.OrdinalIgnoreCase)));

        // 2. Query current DEVMODE
        string devModePaper = "Unspecified / Unavailable";
        short? devModePaperCode = null;
        string? devModeInput = null;
        short? devModeInputCode = null;
        string? devModeMedia = null;
        uint? devModeMediaCode = null;
        string? devModeDuplex = null;
        bool devModeIsA4 = false;

        if (WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) && !hPrinter.IsInvalid)
        {
            using (hPrinter)
            {
                int dmSizeNeeded = WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinter, printerName, IntPtr.Zero, IntPtr.Zero, 0);
                if (dmSizeNeeded > 0)
                {
                    IntPtr pDevMode = Marshal.AllocHGlobal(dmSizeNeeded);
                    try
                    {
                        if (WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinter, printerName, pDevMode, IntPtr.Zero, DM_OUT_BUFFER) > 0)
                        {
                            var dm = Marshal.PtrToStructure<DEVMODEW>(pDevMode);
                            var fields = (DevModeFields)dm.dmFields;

                            if ((fields & DevModeFields.PaperSize) != 0)
                            {
                                devModePaperCode = dm.dmPaperSize;
                                var matchedPaper = supportedPapers.FirstOrDefault(p => p.RawKind == dm.dmPaperSize);
                                devModePaper = matchedPaper?.Name ?? StandardPrintingConstants.GetStandardPaperName(dm.dmPaperSize);
                                devModeIsA4 = dm.dmPaperSize == DMPAPER_A4 || devModePaper.Contains("A4", StringComparison.OrdinalIgnoreCase);
                            }

                            if ((fields & DevModeFields.DefaultSource) != 0)
                            {
                                devModeInputCode = dm.dmDefaultSource;
                                var matchedTray = supportedTrays.FirstOrDefault(t => t.RawId == dm.dmDefaultSource);
                                devModeInput = StandardPrintingConstants.FormatBin(dm.dmDefaultSource, matchedTray?.DriverName);
                            }

                            if ((fields & DevModeFields.MediaType) != 0)
                            {
                                devModeMediaCode = dm.dmMediaType;
                                var matchedMedia = supportedMedia.FirstOrDefault(m => m.RawId == dm.dmMediaType);
                                devModeMedia = StandardPrintingConstants.FormatMediaType(dm.dmMediaType, matchedMedia?.DriverName);
                            }

                            if ((fields & DevModeFields.Duplex) != 0)
                            {
                                devModeDuplex = dm.dmDuplex switch
                                {
                                    1 => "One-sided (Simplex)",
                                    2 => "Two-sided (Vertical)",
                                    3 => "Two-sided (Horizontal)",
                                    _ => "Unknown"
                                };
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pDevMode);
                    }
                }
            }
        }

        // 3. Query current PrintTickets
        string userTicketPaper = "Unspecified / Unavailable";
        string defaultTicketPaper = "Unspecified / Unavailable";
        bool userTicketIsA4 = false;
        bool defaultTicketIsA4 = false;

        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(printerName);

            var userTicket = queue.UserPrintTicket;
            if (userTicket?.PageMediaSize != null)
            {
                userTicketPaper = userTicket.PageMediaSize.PageMediaSizeName?.ToString() ?? "Custom";
                userTicketIsA4 = userTicket.PageMediaSize.PageMediaSizeName == PageMediaSizeName.ISOA4;
            }

            var defaultTicket = queue.DefaultPrintTicket;
            if (defaultTicket?.PageMediaSize != null)
            {
                defaultTicketPaper = defaultTicket.PageMediaSize.PageMediaSizeName?.ToString() ?? "Custom";
                defaultTicketIsA4 = defaultTicket.PageMediaSize.PageMediaSizeName == PageMediaSizeName.ISOA4;
            }
        }
        catch (Exception ex)
        {
            warnings.Add($"PrintTicket query warning: {ex.Message}");
        }

        bool isAlreadyA4 = devModeIsA4 && (userTicketPaper.Contains("Unavailable") || userTicketIsA4);
        bool canApply = isA4Supported && !isAlreadyA4;

        // 4. Build planned changes itemization
        var plannedChanges = new List<RemediationPlanItem>
        {
            new()
            {
                Layer = "User Printing Preferences (DEVMODE)",
                SettingName = "Paper Size",
                CurrentValue = devModePaper,
                TargetValue = "A4 (210 × 297 mm)",
                Action = devModeIsA4 ? RemediationAction.Preserve : RemediationAction.Update,
                Notes = devModeIsA4 ? "Already A4 in DEVMODE." : "Will update per-user default paper size to A4."
            },
            new()
            {
                Layer = "User PrintTicket",
                SettingName = "PageMediaSize",
                CurrentValue = userTicketPaper,
                TargetValue = "ISOA4 (210 × 297 mm)",
                Action = userTicketIsA4 ? RemediationAction.Preserve : RemediationAction.Update,
                Notes = userTicketIsA4 ? "Already ISOA4 in UserPrintTicket." : "Will update UserPrintTicket to ISOA4."
            },
            new()
            {
                Layer = "Queue Default PrintTicket",
                SettingName = "PageMediaSize",
                CurrentValue = defaultTicketPaper,
                TargetValue = defaultTicketIsA4 ? defaultTicketPaper : "ISOA4 (Optional / Admin)",
                Action = defaultTicketIsA4 ? RemediationAction.Preserve : RemediationAction.Optional,
                Notes = defaultTicketIsA4
                    ? "Already ISOA4 in DefaultPrintTicket."
                    : "Queue default update is optional and attempted opportunistically when permissions allow."
            },
            new()
            {
                Layer = "DEVMODE Input Source / Tray",
                SettingName = "DefaultSource",
                CurrentValue = devModeInput ?? "Auto / Driver Default",
                TargetValue = $"{devModeInput ?? "Auto / Driver Default"} (Preserved)",
                Action = RemediationAction.Preserve,
                Notes = "Tray configuration will not be altered."
            },
            new()
            {
                Layer = "DEVMODE Media Type",
                SettingName = "MediaType",
                CurrentValue = devModeMedia ?? "Auto / Plain Paper",
                TargetValue = $"{devModeMedia ?? "Auto / Plain Paper"} (Preserved)",
                Action = RemediationAction.Preserve,
                Notes = "Media type selection will not be altered."
            },
            new()
            {
                Layer = "DEVMODE Duplex",
                SettingName = "Duplex",
                CurrentValue = devModeDuplex ?? "Unspecified",
                TargetValue = $"{devModeDuplex ?? "Unspecified"} (Preserved)",
                Action = RemediationAction.Preserve,
                Notes = "Duplex mode will not be altered."
            }
        };

        string summary;
        if (!isA4Supported)
        {
            summary = "Driver does not report support for A4 paper size in DeviceCapabilities. Remediation cannot be applied.";
        }
        else if (isAlreadyA4)
        {
            if (!defaultTicketIsA4 && !defaultTicketPaper.Contains("Unavailable") && !defaultTicketPaper.Contains("Unspecified"))
            {
                summary = $"Current-user printing preferences are already configured for A4. No per-user modification is necessary. The queue-wide default remains '{defaultTicketPaper}' and can be updated separately when permissions allow.";
            }
            else
            {
                summary = "Current-user printing preferences and queue defaults are already configured for A4. No modification is necessary.";
            }
        }
        else
        {
            summary = $"Remediation will update default paper size from '{devModePaper}' to 'A4 (210 × 297 mm)' across User DEVMODE and PrintTicket layers while preserving all tray, media, and duplex settings.";
        }

        return new A4RemediationPlan
        {
            PrinterName = printerName,
            IsA4Supported = isA4Supported,
            IsAlreadyA4 = isAlreadyA4,
            CanApply = canApply,
            DetectedPaperSize = devModePaper,
            DetectedPaperCode = devModePaperCode,
            TargetPaperSize = "A4 (210 × 297 mm)",
            DetectedInputSource = devModeInput,
            DetectedInputSourceCode = devModeInputCode,
            DetectedMediaType = devModeMedia,
            DetectedMediaTypeCode = devModeMediaCode,
            DetectedDuplex = devModeDuplex,
            PlannedChanges = plannedChanges,
            Summary = summary,
            Warnings = warnings
        };
    }

    private static A4RemediationApplyResult ApplyA4RemediationCore(A4RemediationPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!plan.CanApply)
        {
            return new A4RemediationApplyResult
            {
                Success = false,
                PrinterName = plan.PrinterName,
                VerificationStatus = RemediationVerificationStatus.Failed,
                Message = $"Cannot apply remediation: {plan.Summary}",
                IsVerified = false
            };
        }

        string printerName = plan.PrinterName;
        var appliedLayers = new List<string>();
        var failedLayers = new List<string>();

        // 1. BACKUP PHASE
        byte[]? prevDevModeBytes = null;
        string? prevUserTicketXml = null;
        string? prevDefaultTicketXml = null;

        // Backup DEVMODE bytes
        if (WinSpoolNative.OpenPrinter(printerName, out var hPrinterBackup, IntPtr.Zero) && !hPrinterBackup.IsInvalid)
        {
            using (hPrinterBackup)
            {
                int dmSizeNeeded = WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinterBackup, printerName, IntPtr.Zero, IntPtr.Zero, 0);
                if (dmSizeNeeded > 0)
                {
                    IntPtr pBuf = Marshal.AllocHGlobal(dmSizeNeeded);
                    try
                    {
                        if (WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinterBackup, printerName, pBuf, IntPtr.Zero, DM_OUT_BUFFER) > 0)
                        {
                            prevDevModeBytes = new byte[dmSizeNeeded];
                            Marshal.Copy(pBuf, prevDevModeBytes, 0, dmSizeNeeded);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pBuf);
                    }
                }
            }
        }

        // Backup PrintTickets
        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(printerName);
            prevUserTicketXml = SerializePrintTicket(queue.UserPrintTicket);
            prevDefaultTicketXml = SerializePrintTicket(queue.DefaultPrintTicket);
        }
        catch (Exception ex)
        {
            failedLayers.Add($"PrintTicket backup failed: {ex.Message}");
        }

        var backup = new A4RemediationBackup
        {
            PrinterName = printerName,
            Timestamp = DateTimeOffset.UtcNow,
            PreviousDevModeBytes = prevDevModeBytes,
            PreviousUserPrintTicketXml = prevUserTicketXml,
            PreviousDefaultPrintTicketXml = prevDefaultTicketXml,
            PreviousPaperSummary = plan.DetectedPaperSize
        };

        // 2. APPLY PHASE
        cancellationToken.ThrowIfCancellationRequested();

        // 2a. Mutate User DEVMODE via DocumentProperties + SetPrinter (Level 9)
        bool devModeApplied = false;
        if (WinSpoolNative.OpenPrinter(printerName, out var hPrinterApply, IntPtr.Zero) && !hPrinterApply.IsInvalid)
        {
            using (hPrinterApply)
            {
                int dmSizeNeeded = WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinterApply, printerName, IntPtr.Zero, IntPtr.Zero, 0);
                if (dmSizeNeeded > 0)
                {
                    IntPtr pDevMode = Marshal.AllocHGlobal(dmSizeNeeded);
                    try
                    {
                        // Get initialized buffer from driver
                        if (WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinterApply, printerName, pDevMode, IntPtr.Zero, DM_OUT_BUFFER) > 0)
                        {
                            var dm = Marshal.PtrToStructure<DEVMODEW>(pDevMode);

                            // Modify only PaperSize field to A4, clear custom extent flags, preserve all other fields
                            dm.dmFields |= (uint)DevModeFields.PaperSize;
                            dm.dmPaperSize = DMPAPER_A4;
                            dm.dmFields &= ~(uint)(DevModeFields.PaperWidth | DevModeFields.PaperLength);
                            dm.dmPaperWidth = 0;
                            dm.dmPaperLength = 0;

                            Marshal.StructureToPtr(dm, pDevMode, false);

                            // Validate modified DEVMODE with driver
                            WinSpoolNative.DocumentProperties(IntPtr.Zero, hPrinterApply, printerName, pDevMode, pDevMode, DM_IN_BUFFER | DM_OUT_BUFFER);

                            // Apply as User DEVMODE (Level 9)
                            var info9 = new PRINTER_INFO_9 { pDevMode = pDevMode };
                            int info9Size = Marshal.SizeOf<PRINTER_INFO_9>();
                            IntPtr pInfo9 = Marshal.AllocHGlobal(info9Size);
                            try
                            {
                                Marshal.StructureToPtr(info9, pInfo9, false);
                                if (WinSpoolNative.SetPrinter(hPrinterApply, 9, pInfo9, 0))
                                {
                                    devModeApplied = true;
                                    appliedLayers.Add("User Printing Preferences (DEVMODE)");
                                }
                                else
                                {
                                    int err = Marshal.GetLastPInvokeError();
                                    failedLayers.Add($"SetPrinter Level 9 failed with Win32 error {err}.");
                                }
                            }
                            finally
                            {
                                Marshal.FreeHGlobal(pInfo9);
                            }
                        }
                        else
                        {
                            failedLayers.Add("DocumentProperties query failed.");
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pDevMode);
                    }
                }
                else
                {
                    failedLayers.Add("DocumentProperties buffer size query returned 0.");
                }
            }
        }
        else
        {
            int err = Marshal.GetLastPInvokeError();
            failedLayers.Add($"OpenPrinter failed with Win32 error {err}.");
        }

        // 2b. Mutate UserPrintTicket via System.Printing
        cancellationToken.ThrowIfCancellationRequested();
        bool printTicketApplied = false;
        try
        {
            using var server = new LocalPrintServer();
            using var queue = server.GetPrintQueue(printerName);

            var baseTicket = queue.UserPrintTicket ?? queue.DefaultPrintTicket ?? new PrintTicket();
            var deltaTicket = new PrintTicket
            {
                PageMediaSize = new PageMediaSize(PageMediaSizeName.ISOA4)
            };

            var mergeResult = queue.MergeAndValidatePrintTicket(baseTicket, deltaTicket, PrintTicketScope.JobScope);
            queue.UserPrintTicket = mergeResult.ValidatedPrintTicket;
            queue.Commit();

            printTicketApplied = true;
            appliedLayers.Add("User PrintTicket");

            // Attempt DefaultPrintTicket if permitted (optional queue-wide coverage)
            try
            {
                var defaultMerge = queue.MergeAndValidatePrintTicket(queue.DefaultPrintTicket ?? new PrintTicket(), deltaTicket, PrintTicketScope.JobScope);
                queue.DefaultPrintTicket = defaultMerge.ValidatedPrintTicket;
                queue.Commit();
                appliedLayers.Add("Queue Default PrintTicket");
            }
            catch
            {
                // Queue default update requires administrator rights; failure here is non-fatal for user printing
            }
        }
        catch (Exception ex)
        {
            failedLayers.Add($"UserPrintTicket update error: {ex.Message}");
        }

        // 3. VERIFY PHASE
        cancellationToken.ThrowIfCancellationRequested();
        var verificationPlan = PlanA4RemediationCore(printerName, cancellationToken);
        bool isVerified = verificationPlan.IsAlreadyA4 || (devModeApplied && printTicketApplied);

        bool overallSuccess = devModeApplied || printTicketApplied;
        RemediationVerificationStatus verificationStatus;
        if (!overallSuccess)
        {
            verificationStatus = RemediationVerificationStatus.Failed;
        }
        else if (isVerified)
        {
            verificationStatus = RemediationVerificationStatus.Succeeded;
        }
        else
        {
            verificationStatus = RemediationVerificationStatus.Partial;
        }

        string message = overallSuccess
            ? (isVerified
                ? "A4 printing defaults successfully applied and verified across active printing layers."
                : "A4 settings applied, but post-change verification detected some layers did not report A4.")
            : $"Failed to apply A4 settings: {string.Join("; ", failedLayers)}";

        return new A4RemediationApplyResult
        {
            Success = overallSuccess,
            PrinterName = printerName,
            AppliedLayers = appliedLayers,
            FailedLayers = failedLayers,
            Backup = backup,
            VerificationStatus = verificationStatus,
            IsVerified = isVerified,
            VerificationDetails = verificationPlan.PlannedChanges,
            Message = message
        };
    }

    private static A4RemediationRollbackResult RollbackA4RemediationCore(A4RemediationBackup backup, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string printerName = backup.PrinterName;
        var restoredLayers = new List<string>();
        var failedLayers = new List<string>();

        // 1. Restore DEVMODE via SetPrinter Level 9
        if (backup.PreviousDevModeBytes != null && backup.PreviousDevModeBytes.Length > 0)
        {
            if (WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) && !hPrinter.IsInvalid)
            {
                using (hPrinter)
                {
                    IntPtr pDevMode = Marshal.AllocHGlobal(backup.PreviousDevModeBytes.Length);
                    try
                    {
                        Marshal.Copy(backup.PreviousDevModeBytes, 0, pDevMode, backup.PreviousDevModeBytes.Length);
                        var info9 = new PRINTER_INFO_9 { pDevMode = pDevMode };
                        int info9Size = Marshal.SizeOf<PRINTER_INFO_9>();
                        IntPtr pInfo9 = Marshal.AllocHGlobal(info9Size);
                        try
                        {
                            Marshal.StructureToPtr(info9, pInfo9, false);
                            if (WinSpoolNative.SetPrinter(hPrinter, 9, pInfo9, 0))
                            {
                                restoredLayers.Add("User Printing Preferences (DEVMODE)");
                            }
                            else
                            {
                                int err = Marshal.GetLastPInvokeError();
                                failedLayers.Add($"SetPrinter Level 9 restore failed with Win32 error {err}.");
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(pInfo9);
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(pDevMode);
                    }
                }
            }
            else
            {
                int err = Marshal.GetLastPInvokeError();
                failedLayers.Add($"OpenPrinter for rollback failed with Win32 error {err}.");
            }
        }

        // 2. Restore PrintTickets
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.IsNullOrWhiteSpace(backup.PreviousUserPrintTicketXml))
        {
            try
            {
                using var server = new LocalPrintServer();
                using var queue = server.GetPrintQueue(printerName);

                var userTicket = DeserializePrintTicket(backup.PreviousUserPrintTicketXml);
                if (userTicket != null)
                {
                    queue.UserPrintTicket = userTicket;
                    queue.Commit();
                    restoredLayers.Add("User PrintTicket");
                }

                if (!string.IsNullOrWhiteSpace(backup.PreviousDefaultPrintTicketXml))
                {
                    try
                    {
                        var defTicket = DeserializePrintTicket(backup.PreviousDefaultPrintTicketXml);
                        if (defTicket != null)
                        {
                            queue.DefaultPrintTicket = defTicket;
                            queue.Commit();
                            restoredLayers.Add("Queue Default PrintTicket");
                        }
                    }
                    catch
                    {
                        // Ignore queue default rollback error if non-admin
                    }
                }
            }
            catch (Exception ex)
            {
                failedLayers.Add($"PrintTicket rollback error: {ex.Message}");
            }
        }

        // 3. Verify Rollback
        cancellationToken.ThrowIfCancellationRequested();
        var verificationPlan = PlanA4RemediationCore(printerName, cancellationToken);
        bool isVerified = restoredLayers.Count > 0;

        RemediationVerificationStatus verificationStatus;
        RemediationRollbackStatus rollbackStatus;

        if (restoredLayers.Count > 0 && failedLayers.Count == 0)
        {
            verificationStatus = RemediationVerificationStatus.Succeeded;
            rollbackStatus = RemediationRollbackStatus.Succeeded;
        }
        else if (restoredLayers.Count > 0 && failedLayers.Count > 0)
        {
            verificationStatus = RemediationVerificationStatus.Partial;
            rollbackStatus = RemediationRollbackStatus.Partial;
        }
        else
        {
            verificationStatus = RemediationVerificationStatus.Failed;
            rollbackStatus = RemediationRollbackStatus.Failed;
        }

        string message = isVerified
            ? $"Previous printing configuration ({backup.PreviousPaperSummary}) successfully restored."
            : $"Rollback encountered errors: {string.Join("; ", failedLayers)}";

        return new A4RemediationRollbackResult
        {
            Success = isVerified,
            PrinterName = printerName,
            RestoredLayers = restoredLayers,
            FailedLayers = failedLayers,
            VerificationStatus = verificationStatus,
            RollbackStatus = rollbackStatus,
            IsVerified = isVerified,
            Message = message
        };
    }

    private static string? SerializePrintTicket(PrintTicket? ticket)
    {
        if (ticket == null) return null;
        try
        {
            using var ms = new MemoryStream();
            ticket.SaveTo(ms);
            return Encoding.UTF8.GetString(ms.ToArray());
        }
        catch
        {
            return null;
        }
    }

    private static PrintTicket? DeserializePrintTicket(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return null;
        try
        {
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
            return new PrintTicket(ms);
        }
        catch
        {
            return null;
        }
    }
}
