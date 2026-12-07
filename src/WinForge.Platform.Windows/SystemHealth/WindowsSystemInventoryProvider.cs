using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using WinForge.Core.SystemHealth;
using WinForge.Platform.Windows.Security;

namespace WinForge.Platform.Windows.SystemHealth;

public sealed class WindowsSystemInventoryProvider : ISystemInventoryProvider
{
    private static readonly (string ServiceName, string DisplayName, bool ExpectedRunning)[] KeyServices =
    [
        ("EventLog", "Windows Event Log", true),
        ("Dnscache", "DNS Client", true),
        ("Spooler", "Print Spooler", true),
        ("wuauserv", "Windows Update", false),
        ("WSearch", "Windows Search", false),
        ("WinDefend", "Microsoft Defender Antivirus Service", true)
    ];

    public Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CollectCore(cancellationToken), cancellationToken);
    }

    private static SystemInventorySnapshot CollectCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<SystemInventoryDiagnostic>();
        bool isPartial = false;

        (int osBuild, string osEdition) = ReadOsBuildAndEdition(diagnostics, ref isPartial);
        string processorName = ReadProcessorName();
        (long totalMem, long availMem) = ReadMemoryStatus(diagnostics, ref isPartial);
        bool isAdmin = WindowsPrivilegeProbe.IsCurrentProcessAdministrator();
        IReadOnlyList<DiskVolumeInfo> volumes = ReadVolumes(cancellationToken, diagnostics, ref isPartial);
        IReadOnlyList<WindowsServiceHealthInfo> services = ReadKeyServices(cancellationToken, diagnostics, ref isPartial);

        return new SystemInventorySnapshot(
            MachineName: Environment.MachineName,
            OsDescription: RuntimeInformation.OSDescription,
            OsBuildNumber: osBuild,
            OsEdition: osEdition,
            Architecture: RuntimeInformation.OSArchitecture.ToString(),
            ProcessorName: processorName,
            LogicalProcessorCount: Environment.ProcessorCount,
            TotalMemoryBytes: totalMem,
            AvailableMemoryBytes: availMem,
            Uptime: TimeSpan.FromMilliseconds(Environment.TickCount64),
            IsAdministrator: isAdmin,
            Volumes: volumes,
            KeyServices: services,
            IsPartial: isPartial,
            Diagnostics: diagnostics,
            CollectedAtUtc: DateTimeOffset.UtcNow);
    }

    internal static string NormalizeOsEdition(string? editionId)
    {
        if (string.IsNullOrWhiteSpace(editionId))
            return "Unknown";

        string trimmed = editionId.Trim();
        if (trimmed.StartsWith("Professional", StringComparison.OrdinalIgnoreCase))
            return "Pro";
        if (trimmed.StartsWith("Enterprise", StringComparison.OrdinalIgnoreCase))
            return "Enterprise";
        if (trimmed.StartsWith("Education", StringComparison.OrdinalIgnoreCase))
            return "Education";
        if (trimmed.StartsWith("Home", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Core", StringComparison.OrdinalIgnoreCase))
            return "Home";
        return trimmed;
    }

    private static (int Build, string Edition) ReadOsBuildAndEdition(
        List<SystemInventoryDiagnostic> diagnostics,
        ref bool isPartial)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            if (key is null)
                return (Environment.OSVersion.Version.Build, "Unknown");

            int build = int.TryParse(key.GetValue("CurrentBuildNumber") as string, out int parsedBuild)
                ? parsedBuild
                : Environment.OSVersion.Version.Build;
            string edition = NormalizeOsEdition(key.GetValue("EditionID") as string);
            return (build, edition);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            isPartial = true;
            diagnostics.Add(new("OsRegistryReadFailed", $"Could not read Windows version registry key: {ex.Message}", "CurrentVersion", ex.HResult));
            return (Environment.OSVersion.Version.Build, "Unknown");
        }
    }

    private static string ReadProcessorName()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", writable: false);
            string? name = key?.GetValue("ProcessorNameString") as string;
            return string.IsNullOrWhiteSpace(name) ? "Unknown Processor" : name.Trim();
        }
        catch
        {
            return "Unknown Processor";
        }
    }

    private static (long TotalBytes, long AvailableBytes) ReadMemoryStatus(
        List<SystemInventoryDiagnostic> diagnostics,
        ref bool isPartial)
    {
        var mem = new WindowsSystemHealthNative.MEMORYSTATUSEX
        {
            dwLength = (uint)Marshal.SizeOf<WindowsSystemHealthNative.MEMORYSTATUSEX>()
        };

        if (!WindowsSystemHealthNative.GlobalMemoryStatusEx(ref mem))
        {
            int err = Marshal.GetLastWin32Error();
            isPartial = true;
            diagnostics.Add(new("MemoryQueryFailed", $"GlobalMemoryStatusEx failed with Win32 error {err}.", null, err));
            return (0, 0);
        }

        long total = mem.ullTotalPhys <= (ulong)long.MaxValue ? (long)mem.ullTotalPhys : long.MaxValue;
        long avail = mem.ullAvailPhys <= (ulong)long.MaxValue ? (long)mem.ullAvailPhys : long.MaxValue;
        return (total, avail);
    }

    private static IReadOnlyList<DiskVolumeInfo> ReadVolumes(
        CancellationToken cancellationToken,
        List<SystemInventoryDiagnostic> diagnostics,
        ref bool isPartial)
    {
        var list = new List<DiskVolumeInfo>();
        DriveInfo[] drives;
        try
        {
            drives = DriveInfo.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            isPartial = true;
            diagnostics.Add(new("DriveEnumerationFailed", $"Could not enumerate drives: {ex.Message}", null, ex.HResult));
            return list;
        }

        foreach (DriveInfo drive in drives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                bool ready = drive.IsReady;
                list.Add(new DiskVolumeInfo(
                    Name: drive.Name,
                    RootPath: drive.RootDirectory.FullName,
                    DriveType: drive.DriveType.ToString(),
                    FileSystemFormat: ready ? drive.DriveFormat : null,
                    VolumeLabel: ready ? drive.VolumeLabel : null,
                    IsReady: ready,
                    TotalSizeBytes: ready ? drive.TotalSize : 0,
                    AvailableFreeSpaceBytes: ready ? drive.AvailableFreeSpace : 0));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                isPartial = true;
                diagnostics.Add(new("DriveInspectionFailed", $"Drive '{drive.Name}' inspection failed: {ex.Message}", drive.Name, ex.HResult));
            }
        }

        return list;
    }

    private static IReadOnlyList<WindowsServiceHealthInfo> ReadKeyServices(
        CancellationToken cancellationToken,
        List<SystemInventoryDiagnostic> diagnostics,
        ref bool isPartial)
    {
        var results = new List<WindowsServiceHealthInfo>(KeyServices.Length);
        using WindowsSystemHealthNative.SafeServiceHandle scm = WindowsSystemHealthNative.OpenSCManagerW(
            null,
            null,
            WindowsSystemHealthNative.SC_MANAGER_CONNECT);

        if (scm.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            isPartial = true;
            diagnostics.Add(new("ScmOpenFailed", $"OpenSCManagerW failed with Win32 error {err}.", null, err));
            return results;
        }

        foreach ((string serviceName, string displayName, bool expectedRunning) in KeyServices)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string startMode = ReadServiceStartMode(serviceName);

            using WindowsSystemHealthNative.SafeServiceHandle svc = WindowsSystemHealthNative.OpenServiceW(
                scm,
                serviceName,
                WindowsSystemHealthNative.SERVICE_QUERY_STATUS);

            if (svc.IsInvalid)
            {
                int err = Marshal.GetLastWin32Error();
                isPartial = true;
                string msg = $"OpenServiceW('{serviceName}') failed with Win32 error {err}.";
                diagnostics.Add(new("ServiceQueryFailed", msg, serviceName, err));
                results.Add(new WindowsServiceHealthInfo(serviceName, displayName, "Unavailable", startMode, null, expectedRunning, false, msg));
                continue;
            }

            if (!WindowsSystemHealthNative.QueryServiceStatusEx(
                    svc,
                    WindowsSystemHealthNative.SC_STATUS_PROCESS_INFO,
                    out WindowsSystemHealthNative.SERVICE_STATUS_PROCESS status,
                    Marshal.SizeOf<WindowsSystemHealthNative.SERVICE_STATUS_PROCESS>(),
                    out _))
            {
                int err = Marshal.GetLastWin32Error();
                isPartial = true;
                string msg = $"QueryServiceStatusEx('{serviceName}') failed with Win32 error {err}.";
                diagnostics.Add(new("ServiceQueryFailed", msg, serviceName, err));
                results.Add(new WindowsServiceHealthInfo(serviceName, displayName, "Unknown", startMode, null, expectedRunning, false, msg));
                continue;
            }

            string statusLabel = MapServiceState(status.dwCurrentState);
            int? pid = status.dwCurrentState is
                WindowsSystemHealthNative.SERVICE_RUNNING or
                WindowsSystemHealthNative.SERVICE_PAUSED or
                WindowsSystemHealthNative.SERVICE_PAUSE_PENDING or
                WindowsSystemHealthNative.SERVICE_CONTINUE_PENDING
                ? (status.dwProcessId > 0 && status.dwProcessId <= int.MaxValue ? (int)status.dwProcessId : null)
                : null;

            bool isHealthy = !expectedRunning || status.dwCurrentState == WindowsSystemHealthNative.SERVICE_RUNNING;
            results.Add(new WindowsServiceHealthInfo(
                ServiceName: serviceName,
                DisplayName: displayName,
                Status: statusLabel,
                StartMode: startMode,
                ProcessId: pid,
                IsExpectedRunning: expectedRunning,
                IsHealthy: isHealthy));
        }

        return results;
    }

    private static string MapServiceState(uint state) => state switch
    {
        WindowsSystemHealthNative.SERVICE_STOPPED => "Stopped",
        WindowsSystemHealthNative.SERVICE_START_PENDING => "StartPending",
        WindowsSystemHealthNative.SERVICE_STOP_PENDING => "StopPending",
        WindowsSystemHealthNative.SERVICE_RUNNING => "Running",
        WindowsSystemHealthNative.SERVICE_CONTINUE_PENDING => "ContinuePending",
        WindowsSystemHealthNative.SERVICE_PAUSE_PENDING => "PausePending",
        WindowsSystemHealthNative.SERVICE_PAUSED => "Paused",
        _ => $"Unknown ({state})"
    };

    private static string ReadServiceStartMode(string serviceName)
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{serviceName}", writable: false);
            if (key?.GetValue("Start") is int startVal)
            {
                return startVal switch
                {
                    0 => "Boot",
                    1 => "System",
                    2 => "Automatic",
                    3 => "Manual",
                    4 => "Disabled",
                    _ => startVal.ToString()
                };
            }
        }
        catch
        {
            // Ignore unreadable service registry metadata.
        }

        return "Unknown";
    }
}
