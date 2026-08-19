using System.ComponentModel;
using System.Runtime.InteropServices;
using WinForge.Core.Printing;
using WinForge.Platform.Windows.Native;

namespace WinForge.Platform.Windows.Printing;

/// <summary>
/// Implements <see cref="IPrinterInventoryProvider"/> using native Windows Print Spooler Win32 APIs.
/// </summary>
public sealed class WindowsPrinterInventoryProvider : IPrinterInventoryProvider
{
    /// <summary>
    /// Asynchronously retrieves installed and connected printer queues.
    /// </summary>
    /// <remarks>
    /// Cooperative cancellation is verified before and after native calls and during managed processing.
    /// Note that a <see cref="CancellationToken"/> cannot abort an in-flight synchronous Win32 Print Spooler
    /// or RPC call (such as <c>EnumPrintersW</c> or internal <c>OpenPrinterW</c>) once unmanaged execution has begun.
    /// </remarks>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A read-only list of discovered printer queues.</returns>
    public Task<IReadOnlyList<PrinterQueueInfo>> GetPrintersAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => EnumeratePrintersCore(cancellationToken), cancellationToken);
    }

    private static IReadOnlyList<PrinterQueueInfo> EnumeratePrintersCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? defaultPrinterName = GetDefaultPrinterName();

        cancellationToken.ThrowIfCancellationRequested();

        uint flags = WinSpoolNative.PRINTER_ENUM_LOCAL | WinSpoolNative.PRINTER_ENUM_CONNECTIONS;
        const uint level = 2;

        WinSpoolNative.EnumPrinters(flags, null, level, IntPtr.Zero, 0, out uint bytesNeeded, out _);
        int initialError = Marshal.GetLastPInvokeError();

        if (bytesNeeded == 0)
        {
            if (initialError != WinSpoolNative.ERROR_SUCCESS && initialError != WinSpoolNative.ERROR_INSUFFICIENT_BUFFER)
            {
                throw new Win32Exception(initialError, $"EnumPrinters buffer size query failed with Win32 error {initialError}.");
            }

            return Array.Empty<PrinterQueueInfo>();
        }

        nint bufferSize = checked((nint)bytesNeeded);
        IntPtr pBuffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!WinSpoolNative.EnumPrinters(flags, null, level, pBuffer, bytesNeeded, out _, out uint returnedCount))
            {
                int enumError = Marshal.GetLastPInvokeError();
                throw new Win32Exception(enumError, $"EnumPrinters enumeration failed with Win32 error {enumError}.");
            }

            if (returnedCount == 0)
            {
                return Array.Empty<PrinterQueueInfo>();
            }

            var printers = new List<PrinterQueueInfo>((int)returnedCount);
            int structSize = Marshal.SizeOf<PRINTER_INFO_2>();

            for (int i = 0; i < returnedCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                IntPtr structPtr = IntPtr.Add(pBuffer, i * structSize);
                var info = Marshal.PtrToStructure<PRINTER_INFO_2>(structPtr);

                string? printerName = Marshal.PtrToStringUni(info.pPrinterName);
                if (string.IsNullOrWhiteSpace(printerName))
                {
                    continue;
                }

                string? serverName = Marshal.PtrToStringUni(info.pServerName);
                string? shareName = Marshal.PtrToStringUni(info.pShareName);
                string? portName = Marshal.PtrToStringUni(info.pPortName);
                string? driverName = Marshal.PtrToStringUni(info.pDriverName);
                string? comment = Marshal.PtrToStringUni(info.pComment);
                string? location = Marshal.PtrToStringUni(info.pLocation);
                string? printProcessor = Marshal.PtrToStringUni(info.pPrintProcessor);
                string? dataType = Marshal.PtrToStringUni(info.pDatatype);

                bool isShared = (info.Attributes & (uint)PrinterAttributes.PRINTER_ATTRIBUTE_SHARED) != 0;
                bool isNetwork = (info.Attributes & (uint)PrinterAttributes.PRINTER_ATTRIBUTE_NETWORK) != 0;
                bool isLocal = (info.Attributes & (uint)PrinterAttributes.PRINTER_ATTRIBUTE_LOCAL) != 0;

                // Determine default status: GetDefaultPrinterW is the sole authoritative source for per-user defaults.
                // If GetDefaultPrinterW returned no configured default (e.g. ERROR_FILE_NOT_FOUND), IsDefault is false.
                bool isDefault = !string.IsNullOrEmpty(defaultPrinterName) &&
                    string.Equals(printerName, defaultPrinterName, StringComparison.OrdinalIgnoreCase);

                printers.Add(new PrinterQueueInfo
                {
                    Name = printerName,
                    ServerName = serverName,
                    ShareName = shareName,
                    PortName = portName,
                    DriverName = driverName,
                    Comment = comment,
                    Location = location,
                    PrintProcessor = printProcessor,
                    DataType = dataType,
                    IsDefault = isDefault,
                    IsShared = isShared,
                    IsNetwork = isNetwork,
                    IsLocal = isLocal,
                    Status = (PrinterQueueStatus)info.Status,
                    JobCount = (int)info.cJobs
                });
            }

            return printers;
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }
    }

    private static string? GetDefaultPrinterName()
    {
        uint cchNeeded = 0;
        WinSpoolNative.GetDefaultPrinter(IntPtr.Zero, ref cchNeeded);
        int lastError = Marshal.GetLastPInvokeError();

        if (cchNeeded == 0 || lastError == WinSpoolNative.ERROR_FILE_NOT_FOUND)
        {
            return null;
        }

        nint bufferSize = checked((nint)cchNeeded * sizeof(char));
        IntPtr pBuffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            if (WinSpoolNative.GetDefaultPrinter(pBuffer, ref cchNeeded))
            {
                return Marshal.PtrToStringUni(pBuffer);
            }

            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(pBuffer);
        }
    }
}
