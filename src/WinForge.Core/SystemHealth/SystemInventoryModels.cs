namespace WinForge.Core.SystemHealth;

public sealed record SystemInventoryDiagnostic(
    string Code,
    string Message,
    string? Target = null,
    int? ErrorCode = null);

public sealed record DiskVolumeInfo(
    string Name,
    string RootPath,
    string DriveType,
    string? FileSystemFormat,
    string? VolumeLabel,
    bool IsReady,
    long TotalSizeBytes,
    long AvailableFreeSpaceBytes)
{
    public double? UsedPercent => TotalSizeBytes > 0
        ? Math.Round((TotalSizeBytes - AvailableFreeSpaceBytes) * 100.0 / TotalSizeBytes, 1)
        : null;
}

public sealed record WindowsServiceHealthInfo(
    string ServiceName,
    string DisplayName,
    string Status,
    string StartMode,
    int? ProcessId,
    bool IsExpectedRunning,
    bool IsHealthy,
    string? DiagnosticMessage = null);

public sealed record SystemInventorySnapshot(
    string MachineName,
    string OsDescription,
    int OsBuildNumber,
    string OsEdition,
    string Architecture,
    string ProcessorName,
    int LogicalProcessorCount,
    long TotalMemoryBytes,
    long AvailableMemoryBytes,
    TimeSpan Uptime,
    bool IsAdministrator,
    IReadOnlyList<DiskVolumeInfo> Volumes,
    IReadOnlyList<WindowsServiceHealthInfo> KeyServices,
    bool IsPartial,
    IReadOnlyList<SystemInventoryDiagnostic> Diagnostics,
    DateTimeOffset CollectedAtUtc);

public interface ISystemInventoryProvider
{
    Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default);
}
