using Microsoft.Win32.SafeHandles;

namespace WinForge.Platform.Windows.Native;

/// <summary>
/// SafeHandle wrapper for Windows Print Spooler printer handles opened via OpenPrinterW.
/// </summary>
internal sealed class SafePrinterHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePrinterHandle() : base(ownsHandle: true)
    {
    }

    protected override bool ReleaseHandle()
    {
        return WinSpoolNative.ClosePrinter(handle);
    }
}
