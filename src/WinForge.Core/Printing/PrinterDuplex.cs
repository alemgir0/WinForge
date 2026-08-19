namespace WinForge.Core.Printing;

/// <summary>
/// Specifies the duplex (double-sided) printing mode.
/// </summary>
public enum PrinterDuplex
{
    Unknown = 0,
    Simplex = 1,
    Vertical = 2,   // Long-edge binding
    Horizontal = 3  // Short-edge binding
}
