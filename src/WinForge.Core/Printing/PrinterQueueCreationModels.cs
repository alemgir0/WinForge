using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// Immutable representation of an installed Windows printer driver.
/// </summary>
public sealed record InstalledDriverInfo
{
    public required string Name { get; init; }
    public string? Environment { get; init; }
    public uint? Version { get; init; }
}

/// <summary>
/// Immutable representation of an existing Windows printer port.
/// </summary>
public sealed record ExistingPortInfo
{
    public required string Name { get; init; }
    public string? MonitorName { get; init; }
    public string? Description { get; init; }
    public uint? PortType { get; init; }
}

/// <summary>
/// Request parameters for creating a new Windows printer queue using an existing driver and port.
/// Print processor and data type are resolved by the provider from Windows configuration state.
/// </summary>
public sealed record PrinterQueueCreationRequest
{
    public required string QueueName { get; init; }
    public required string DriverName { get; init; }
    public required string PortName { get; init; }
}

/// <summary>
/// Specifies how the data type for a printer queue is resolved.
/// </summary>
public enum PrinterQueueDataTypeResolution
{
    /// <summary>
    /// The data type was explicitly resolved from a template queue or DRIVER_INFO_8 default data type.
    /// </summary>
    Explicit = 0,

    /// <summary>
    /// The driver does not specify a default data type; Windows Print Spooler chooses a supported default during queue creation.
    /// </summary>
    WindowsDefault = 1
}

/// <summary>
/// A read-only pre-execution remediation plan outlining the creation of a new Windows printer queue.
/// </summary>
public sealed record PrinterQueueCreationPlan
{
    public required string QueueName { get; init; }
    public required string DriverName { get; init; }
    public required string PortName { get; init; }
    public string PrintProcessor { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public PrinterQueueDataTypeResolution DataTypeResolution { get; init; } = PrinterQueueDataTypeResolution.Explicit;
    public bool DriverExists { get; init; }
    public bool PortExists { get; init; }
    public bool QueueAlreadyExists { get; init; }
    public bool PrintConfigurationResolved { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<RemediationPlanItem> PlannedChanges { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Receipt capturing execution metadata for a printer queue created by WinForge.
/// Note: Automatic rollback is unsupported; deletion must be performed explicitly via Safe Remove Printer Queue.
/// </summary>
public sealed record PrinterQueueCreationReceipt
{
    public required string QueueName { get; init; }
    public required string DriverName { get; init; }
    public required string PortName { get; init; }
    public string PrintProcessor { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Result of executing a printer queue creation, including verification status.
/// </summary>
public sealed record PrinterQueueCreationApplyResult
{
    public bool Success { get; init; }
    public required string QueueName { get; init; }
    public PrinterQueueCreationReceipt? Receipt { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus => RemediationRollbackStatus.Unavailable;
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
    public bool CanRollback => false;
}

/// <summary>
/// Defines the contract for discovering drivers/ports, planning, and creating printer queues on Windows.
/// </summary>
public interface IPrinterQueueCreationProvider
{
    Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ExistingPortInfo>> GetExistingPortsAsync(CancellationToken cancellationToken = default);
    Task<PrinterQueueCreationPlan> PlanPrinterQueueCreationAsync(PrinterQueueCreationRequest request, CancellationToken cancellationToken = default);
    Task<PrinterQueueCreationApplyResult> ApplyPrinterQueueCreationAsync(PrinterQueueCreationPlan plan, CancellationToken cancellationToken = default);
}
