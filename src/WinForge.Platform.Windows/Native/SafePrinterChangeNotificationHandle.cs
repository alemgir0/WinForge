using Microsoft.Win32.SafeHandles;

namespace WinForge.Platform.Windows.Native;

/// <summary>
/// SafeHandle wrapper for printer change notification handles returned by FindFirstPrinterChangeNotification.
/// </summary>
internal sealed class SafePrinterChangeNotificationHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public SafePrinterChangeNotificationHandle() : base(true)
    {
    }

    public SafePrinterChangeNotificationHandle(IntPtr handle, bool ownsHandle) : base(ownsHandle)
    {
        SetHandle(handle);
    }

    protected override bool ReleaseHandle()
    {
        return WinSpoolNative.FindClosePrinterChangeNotification(handle);
    }
}
