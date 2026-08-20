using WinForge.App.Presentation;
using WinForge.Core.Printing;

namespace WinForge.App.ViewModels;

/// <summary>
/// Presentation ViewModel representing an individual printer queue item.
/// </summary>
public sealed class PrinterItemViewModel : ObservableObject
{
    public PrinterItemViewModel(PrinterQueueInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        Name = info.Name;
        IsDefault = info.IsDefault;
        Status = info.Status;
        DriverName = info.DriverName;
        PortName = info.PortName;
        PortDisplayName = PortFormatter.Format(info.PortName);
        JobCount = info.JobCount;
        Location = info.Location;
        ShareName = info.ShareName;
        ServerName = info.ServerName;
        IsShared = info.IsShared;
        IsNetwork = info.IsNetwork;
        IsLocal = info.IsLocal;

        var (statusText, severity) = PrinterStatusFormatter.GetStatusInfo(info.Status);
        StatusText = statusText;
        StatusSeverity = severity;
    }

    public string Name { get; }
    public bool IsDefault { get; }
    public bool CanSetAsDefault => !IsDefault;
    public PrinterQueueStatus Status { get; }
    public string StatusText { get; }
    public PrinterStatusSeverity StatusSeverity { get; }
    public string? DriverName { get; }
    public bool HasDriverName => !string.IsNullOrWhiteSpace(DriverName);
    public string? PortName { get; }
    public string PortDisplayName { get; }
    public bool HasPortName => !string.IsNullOrWhiteSpace(PortName);
    public int JobCount { get; }
    public string JobCountText => JobCount == 1 ? "1 job" : $"{JobCount} jobs";
    public string? Location { get; }
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);
    public bool HasDisplayLocation => !string.IsNullOrWhiteSpace(Location) &&
                                      !Location.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                                      !Location.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    public string? ShareName { get; }
    public bool HasShareName => !string.IsNullOrWhiteSpace(ShareName);
    public string? ServerName { get; }
    public bool HasServerName => !string.IsNullOrWhiteSpace(ServerName);
    public bool IsShared { get; }
    public bool IsNetwork { get; }
    public bool IsLocal { get; }
}
