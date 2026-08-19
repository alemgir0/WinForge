using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Printing;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Native Windows implementation of <see cref="IPrinterJobMonitor"/> using Spooler Change Notifications and GetJob Level 2.
/// </summary>
public sealed class WindowsPrinterJobMonitor : IPrinterJobMonitor
{
    public Task<IReadOnlyList<uint>> GetCurrentJobIdsAsync(string printerName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) || hPrinter.IsInvalid)
            {
                return (IReadOnlyList<uint>)Array.Empty<uint>();
            }

            using (hPrinter)
            {
                return GetActiveJobIds(hPrinter);
            }
        }, cancellationToken);
    }

    public Task<PrinterJobSnapshot?> WaitForNextJobAsync(string printerName, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(printerName);

        return Task.Run(() => WaitForNextJobCore(printerName, cancellationToken), cancellationToken);
    }

    private static PrinterJobSnapshot? WaitForNextJobCore(string printerName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!WinSpoolNative.OpenPrinter(printerName, out var hPrinter, IntPtr.Zero) || hPrinter.IsInvalid)
        {
            int err = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException($"OpenPrinter failed for '{printerName}' with Win32 error {err}.");
        }

        using (hPrinter)
        {
            // 1. Snapshot existing initial Job IDs so they are ignored
            var initialJobIds = new HashSet<uint>(GetActiveJobIds(hPrinter));

            // 2. Register printer change notification filter
            uint filter = WinSpoolNative.PRINTER_CHANGE_ADD_JOB |
                          WinSpoolNative.PRINTER_CHANGE_SET_JOB |
                          WinSpoolNative.PRINTER_CHANGE_WRITE_JOB;

            var hChange = WinSpoolNative.FindFirstPrinterChangeNotification(hPrinter, filter, 0, IntPtr.Zero);
            if (hChange.IsInvalid)
            {
                int err = Marshal.GetLastPInvokeError();
                throw new InvalidOperationException($"FindFirstPrinterChangeNotification failed with Win32 error {err}.");
            }

            using (hChange)
            {
                using var changeEvent = new AutoResetEvent(false)
                {
                    SafeWaitHandle = new SafeWaitHandle(hChange.DangerousGetHandle(), ownsHandle: false)
                };

                WaitHandle[] waitHandles = [changeEvent, cancellationToken.WaitHandle];

                while (!cancellationToken.IsCancellationRequested)
                {
                    int index = WaitHandle.WaitAny(waitHandles, 250);

                    if (index == 1 || cancellationToken.IsCancellationRequested)
                    {
                        // Cancellation requested
                        return null;
                    }

                    if (index == 0) // Change notification signaled
                    {
                        if (WinSpoolNative.FindNextPrinterChangeNotification(hChange, out _, IntPtr.Zero, out var pNotifyInfo))
                        {
                            if (pNotifyInfo != IntPtr.Zero)
                            {
                                WinSpoolNative.FreePrinterNotifyInfo(pNotifyInfo);
                            }
                        }

                        // Inspect queue immediately for newly added jobs
                        var currentJobs = EnumJobsLevel2(hPrinter);
                        var newJob = currentJobs.FirstOrDefault(j => !initialJobIds.Contains(j.JobId));

                        if (newJob.JobId != 0)
                        {
                            // Retrieve full job info level 2
                            return GetJobSnapshot(hPrinter, newJob.JobId, printerName);
                        }
                    }
                }
            }
        }

        return null;
    }

    private static IReadOnlyList<uint> GetActiveJobIds(SafePrinterHandle hPrinter)
    {
        WinSpoolNative.EnumJobs(hPrinter, 0, 100, 1, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return Array.Empty<uint>();
        }

        IntPtr pBuf = Marshal.AllocHGlobal((nint)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumJobs(hPrinter, 0, 100, 1, pBuf, bytesNeeded, out _, out uint countReturned) && countReturned > 0)
            {
                var list = new List<uint>((int)countReturned);
                int structSize = Marshal.SizeOf<JOB_INFO_1>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr structPtr = IntPtr.Add(pBuf, i * structSize);
                    var job1 = Marshal.PtrToStructure<JOB_INFO_1>(structPtr);
                    list.Add(job1.JobId);
                }
                return list;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuf);
        }

        return Array.Empty<uint>();
    }

    private static IReadOnlyList<(uint JobId, string? Document)> EnumJobsLevel2(SafePrinterHandle hPrinter)
    {
        WinSpoolNative.EnumJobs(hPrinter, 0, 100, 2, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        if (bytesNeeded == 0)
        {
            return Array.Empty<(uint, string?)>();
        }

        IntPtr pBuf = Marshal.AllocHGlobal((nint)bytesNeeded);
        try
        {
            if (WinSpoolNative.EnumJobs(hPrinter, 0, 100, 2, pBuf, bytesNeeded, out _, out uint countReturned) && countReturned > 0)
            {
                var list = new List<(uint, string?)>((int)countReturned);
                int structSize = Marshal.SizeOf<JOB_INFO_2>();
                for (int i = 0; i < countReturned; i++)
                {
                    IntPtr structPtr = IntPtr.Add(pBuf, i * structSize);
                    var job2 = Marshal.PtrToStructure<JOB_INFO_2>(structPtr);
                    string? doc = job2.pDocument != IntPtr.Zero ? Marshal.PtrToStringUni(job2.pDocument) : null;
                    list.Add((job2.JobId, doc));
                }
                return list;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(pBuf);
        }

        return Array.Empty<(uint, string?)>();
    }

    private static PrinterJobSnapshot GetJobSnapshot(SafePrinterHandle hPrinter, uint jobId, string printerName)
    {
        WinSpoolNative.GetJob(hPrinter, jobId, 2, IntPtr.Zero, 0, out uint bytesNeeded);
        if (bytesNeeded == 0)
        {
            return new PrinterJobSnapshot
            {
                JobId = jobId,
                PrinterName = printerName,
                JobStatus = "Completed",
                CaptureWarning = $"Job {jobId} completed and left the spool queue before detailed parameters could be retrieved."
            };
        }

        IntPtr pBuf = Marshal.AllocHGlobal((nint)bytesNeeded);
        try
        {
            if (WinSpoolNative.GetJob(hPrinter, jobId, 2, pBuf, bytesNeeded, out _))
            {
                var info = Marshal.PtrToStructure<JOB_INFO_2>(pBuf);
                return MapJobInfoToSnapshot(info, printerName);
            }

            int err = Marshal.GetLastPInvokeError();
            return new PrinterJobSnapshot
            {
                JobId = jobId,
                PrinterName = printerName,
                JobStatus = "Error",
                CaptureWarning = $"GetJob failed with Win32 error {err}."
            };
        }
        finally
        {
            Marshal.FreeHGlobal(pBuf);
        }
    }

    private static PrinterJobSnapshot MapJobInfoToSnapshot(JOB_INFO_2 job, string fallbackPrinterName)
    {
        string printerName = job.pPrinterName != IntPtr.Zero
            ? Marshal.PtrToStringUni(job.pPrinterName) ?? fallbackPrinterName
            : fallbackPrinterName;

        string? docName = job.pDocument != IntPtr.Zero ? Marshal.PtrToStringUni(job.pDocument) : null;
        string? userName = job.pUserName != IntPtr.Zero ? Marshal.PtrToStringUni(job.pUserName) : null;
        string? machineName = job.pMachineName != IntPtr.Zero ? Marshal.PtrToStringUni(job.pMachineName) : null;
        string? driverName = job.pDriverName != IntPtr.Zero ? Marshal.PtrToStringUni(job.pDriverName) : null;
        string? dataType = job.pDatatype != IntPtr.Zero ? Marshal.PtrToStringUni(job.pDatatype) : null;
        string? printProcessor = job.pPrintProcessor != IntPtr.Zero ? Marshal.PtrToStringUni(job.pPrintProcessor) : null;

        string status = job.pStatus != IntPtr.Zero ? (Marshal.PtrToStringUni(job.pStatus) ?? "Spooling") : FormatJobStatus(job.Status);
        var submittedAt = job.Submitted.ToDateTimeOffset();

        PrinterJobConfigurationSnapshot? configSnapshot = null;
        string? captureWarning = null;

        if (job.pDevMode != IntPtr.Zero)
        {
            try
            {
                var dm = Marshal.PtrToStructure<DEVMODEW>(job.pDevMode);
                configSnapshot = MapDevModeToJobConfig(dm, printerName);
            }
            catch (Exception ex)
            {
                captureWarning = $"Error parsing job DEVMODE: {ex.Message}";
            }
        }
        else
        {
            captureWarning = "Job DEVMODE unavailable (driver or application spool pipeline did not attach DEVMODE).";
        }

        return new PrinterJobSnapshot
        {
            JobId = job.JobId,
            PrinterName = printerName,
            DocumentName = docName,
            UserName = userName,
            MachineName = machineName,
            DriverName = driverName,
            DataType = dataType,
            PrintProcessor = printProcessor,
            SubmittedAt = submittedAt,
            JobStatus = status,
            SizeBytes = job.Size,
            TotalPages = job.TotalPages,
            PagesPrinted = job.PagesPrinted,
            Configuration = configSnapshot,
            CaptureWarning = captureWarning
        };
    }

    private static PrinterJobConfigurationSnapshot MapDevModeToJobConfig(DEVMODEW dm, string? printerName = null)
    {
        var fields = (DevModeFields)dm.dmFields;

        // Paper
        string? paperName = null;
        short? paperCode = null;
        if ((fields & DevModeFields.PaperSize) != 0)
        {
            paperCode = dm.dmPaperSize;
            paperName = StandardPrintingConstants.GetStandardPaperName(dm.dmPaperSize);
        }

        // FormName
        string? formName = null;
        if ((fields & DevModeFields.FormName) != 0 && !string.IsNullOrWhiteSpace(dm.dmFormName))
        {
            formName = dm.dmFormName.Trim();
        }

        // Media Type (Dynamically resolved against printer driver capabilities)
        string? mediaType = null;
        uint? mediaCode = null;
        if ((fields & DevModeFields.MediaType) != 0)
        {
            mediaCode = dm.dmMediaType;

            string? driverMediaName = null;
            if (!string.IsNullOrWhiteSpace(printerName))
            {
                try
                {
                    var supportedMedia = WindowsPrinterCapabilityReader.QuerySupportedMediaTypes(printerName);
                    var matched = supportedMedia.FirstOrDefault(m => m.RawId == dm.dmMediaType);
                    if (matched != null && !string.IsNullOrWhiteSpace(matched.DriverName))
                    {
                        driverMediaName = matched.DriverName;
                    }
                }
                catch
                {
                    // Fallback to standard constant naming if capability query fails
                }
            }

            mediaType = StandardPrintingConstants.FormatMediaType(dm.dmMediaType, driverMediaName);
        }

        // Input Source (Dynamically resolved against printer driver capabilities)
        string? inputSource = null;
        short? inputCode = null;
        if ((fields & DevModeFields.DefaultSource) != 0)
        {
            inputCode = dm.dmDefaultSource;

            string? driverBinName = null;
            if (!string.IsNullOrWhiteSpace(printerName))
            {
                try
                {
                    var supportedTrays = WindowsPrinterCapabilityReader.QuerySupportedTrays(printerName);
                    var matched = supportedTrays.FirstOrDefault(b => b.RawId == dm.dmDefaultSource);
                    if (matched != null && !string.IsNullOrWhiteSpace(matched.DriverName))
                    {
                        driverBinName = matched.DriverName;
                    }
                }
                catch
                {
                    // Fallback to standard constant naming if capability query fails
                }
            }

            inputSource = StandardPrintingConstants.FormatBin(dm.dmDefaultSource, driverBinName);
        }

        // Orientation
        var orientation = PrinterOrientation.Unknown;
        if ((fields & DevModeFields.Orientation) != 0)
        {
            orientation = dm.dmOrientation switch
            {
                1 => PrinterOrientation.Portrait,
                2 => PrinterOrientation.Landscape,
                _ => PrinterOrientation.Unknown
            };
        }

        // Duplex
        var duplex = PrinterDuplex.Unknown;
        if ((fields & DevModeFields.Duplex) != 0)
        {
            duplex = dm.dmDuplex switch
            {
                1 => PrinterDuplex.Simplex,
                2 => PrinterDuplex.Vertical,
                3 => PrinterDuplex.Horizontal,
                _ => PrinterDuplex.Unknown
            };
        }

        // Color
        var color = PrinterColorMode.Unknown;
        if ((fields & DevModeFields.Color) != 0)
        {
            color = dm.dmColor switch
            {
                1 => PrinterColorMode.Monochrome,
                2 => PrinterColorMode.Color,
                _ => PrinterColorMode.Unknown
            };
        }

        int? copies = (fields & DevModeFields.Copies) != 0 && dm.dmCopies > 0 ? dm.dmCopies : null;
        int? scale = (fields & DevModeFields.Scale) != 0 && dm.dmScale > 0 ? dm.dmScale : null;

        return new PrinterJobConfigurationSnapshot
        {
            Paper = paperName,
            PaperCode = paperCode,
            FormName = formName,
            MediaType = mediaType,
            MediaTypeCode = mediaCode,
            InputSource = inputSource,
            InputSourceCode = inputCode,
            Orientation = orientation,
            Duplex = duplex,
            Color = color,
            Copies = copies,
            Scale = scale,
            Fields = fields,
            PublicDevModeSize = dm.dmSize,
            DriverPrivateDataSize = dm.dmDriverExtra,
            HasDevMode = true
        };
    }

    private static string FormatJobStatus(uint status)
    {
        if (status == 0) return "Spooling / Queued";
        var parts = new List<string>();
        if ((status & 0x00000001) != 0) parts.Add("Paused");
        if ((status & 0x00000002) != 0) parts.Add("Error");
        if ((status & 0x00000004) != 0) parts.Add("Deleting");
        if ((status & 0x00000008) != 0) parts.Add("Spooling");
        if ((status & 0x00000010) != 0) parts.Add("Printing");
        if ((status & 0x00000020) != 0) parts.Add("Offline");
        if ((status & 0x00000040) != 0) parts.Add("PaperOut");
        if ((status & 0x00000080) != 0) parts.Add("Printed");
        if ((status & 0x00000100) != 0) parts.Add("Deleted");
        if ((status & 0x00000200) != 0) parts.Add("Blocked");
        if ((status & 0x00000400) != 0) parts.Add("UserIntervention");
        if ((status & 0x00000800) != 0) parts.Add("Restarted");
        if ((status & 0x00001000) != 0) parts.Add("Complete");
        if ((status & 0x00002000) != 0) parts.Add("Retained");

        return parts.Count > 0 ? string.Join(", ", parts) : "Spooling";
    }
}
