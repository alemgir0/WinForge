using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// Request parameters for creating a new Windows network printer using a new Standard TCP/IP port
/// and an existing locally installed printer driver.
/// </summary>
public sealed record NetworkPrinterCreationRequest
{
    public string QueueName { get; init; } = string.Empty;
    public string DriverName { get; init; } = string.Empty;
    public string PortName { get; init; } = string.Empty;
    public string IPv4Address { get; init; } = string.Empty;
    public int TcpPort { get; init; } = 9100;
}

/// <summary>
/// Strongly typed discriminator identifying the exact logical mutation step in a network printer creation plan.
/// </summary>
public enum NetworkPrinterCreationStepKind
{
    None = 0,
    CreateTcpIpPort = 1,
    CreatePrinterQueue = 2
}

/// <summary>
/// A strongly typed plan item for network printer creation that pairs common display/remediation
/// semantics with a strict logical step discriminator.
/// </summary>
public sealed record NetworkPrinterCreationPlanItem
{
    public NetworkPrinterCreationStepKind StepKind { get; init; } = NetworkPrinterCreationStepKind.None;

    public required string Layer { get; init; }

    public required string SettingName { get; init; }

    public required string CurrentValue { get; init; }

    public required string TargetValue { get; init; }

    public RemediationAction Action { get; init; } = RemediationAction.Preserve;

    public string? Notes { get; init; }

    public bool WillChange => Action == RemediationAction.Update;

    public string ActionLabel => Action switch
    {
        RemediationAction.Preserve => "Preserve",
        RemediationAction.Update => "Update",
        RemediationAction.Optional => "Optional",
        _ => Action.ToString()
    };
}

/// <summary>
/// A read-only pre-execution remediation plan outlining the creation of both a Windows Standard TCP/IP
/// printer port and a Windows printer queue using an existing installed driver.
/// </summary>
public sealed record NetworkPrinterCreationPlan
{
    public string QueueName { get; init; } = string.Empty;
    public string DriverName { get; init; } = string.Empty;
    public string PortName { get; init; } = string.Empty;
    public string IPv4Address { get; init; } = string.Empty;
    public int TcpPort { get; init; } = 9100;
    public string Protocol { get; init; } = "RAW";
    public bool SnmpEnabled { get; init; }
    public string PrintProcessor { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public PrinterQueueDataTypeResolution DataTypeResolution { get; init; } = PrinterQueueDataTypeResolution.Explicit;
    public bool DriverExists { get; init; }
    public bool PrintConfigurationResolved { get; init; }
    public bool QueueAlreadyExists { get; init; }
    public bool PortAlreadyExists { get; init; }
    public bool StandardTcpIpMonitorAvailable { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<NetworkPrinterCreationPlanItem> PlannedChanges { get; init; } = Array.Empty<NetworkPrinterCreationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Receipt capturing execution metadata for a network printer created by WinForge.
/// Note: Automatic composite rollback is unsupported.
/// </summary>
public sealed record NetworkPrinterCreationReceipt
{
    public required string QueueName { get; init; }
    public required string DriverName { get; init; }
    public required string PortName { get; init; }
    public required string IPv4Address { get; init; }
    public int TcpPort { get; init; }
    public string Protocol { get; init; } = "RAW";
    public bool SnmpEnabled { get; init; }
    public string PrintProcessor { get; init; } = string.Empty;
    public string DataType { get; init; } = string.Empty;
    public bool PortCreated { get; init; }
    public bool PortVerified { get; init; }
    public bool QueueCreated { get; init; }
    public bool QueueVerified { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Result of executing a composite network printer creation (port creation + queue creation).
/// </summary>
public sealed record NetworkPrinterCreationApplyResult
{
    public bool Success { get; init; }
    public required string QueueName { get; init; }
    public required string PortName { get; init; }
    public NetworkPrinterCreationReceipt? Receipt { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus => RemediationRollbackStatus.Unavailable;
    public bool CanRollback => false;
    public TcpIpPrinterPortCreationApplyResult? PortStepResult { get; init; }
    public PrinterQueueCreationApplyResult? QueueStepResult { get; init; }
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Defines the contract for discovering drivers/monitor, planning, and creating network printers on Windows.
/// </summary>
public interface INetworkPrinterCreationProvider
{
    Task<IReadOnlyList<InstalledDriverInfo>> GetInstalledDriversAsync(CancellationToken cancellationToken = default);
    Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default);
    Task<NetworkPrinterCreationPlan> PlanNetworkPrinterCreationAsync(NetworkPrinterCreationRequest request, CancellationToken cancellationToken = default);
    Task<NetworkPrinterCreationApplyResult> ApplyNetworkPrinterCreationAsync(NetworkPrinterCreationPlan plan, CancellationToken cancellationToken = default);
}
