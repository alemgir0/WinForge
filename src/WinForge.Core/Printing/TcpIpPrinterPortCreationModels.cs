using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// Request parameters for creating a new Windows Standard TCP/IP printer port.
/// Scope is strictly limited to IPv4 literal targets, RAW protocol, and configurable TCP destination port.
/// </summary>
public sealed record TcpIpPrinterPortCreationRequest
{
    /// <summary>
    /// User-specified or suggested port name (e.g., "IP_192.168.1.50").
    /// </summary>
    public required string PortName { get; init; }

    /// <summary>
    /// Validated IPv4 address literal (e.g., "192.168.1.50").
    /// </summary>
    public required string IPv4Address { get; init; }

    /// <summary>
    /// TCP destination port number (default: 9100).
    /// </summary>
    public int TcpPort { get; init; } = 9100;
}

/// <summary>
/// A read-only pre-execution remediation plan outlining the creation of a Windows Standard TCP/IP printer port.
/// </summary>
public sealed record TcpIpPrinterPortCreationPlan
{
    public required string PortName { get; init; }
    public required string IPv4Address { get; init; }
    public int TcpPort { get; init; } = 9100;
    public string Protocol { get; init; } = "RAW";
    public bool SnmpEnabled { get; init; }
    public bool PortAlreadyExists { get; init; }
    public bool StandardTcpIpMonitorAvailable { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<RemediationPlanItem> PlannedChanges { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Receipt capturing execution metadata for a Standard TCP/IP printer port created by WinForge.
/// Note: Automatic rollback is unsupported; port deletion must be performed explicitly.
/// </summary>
public sealed record TcpIpPrinterPortCreationReceipt
{
    public required string PortName { get; init; }
    public required string IPv4Address { get; init; }
    public int TcpPort { get; init; }
    public string Protocol { get; init; } = "RAW";
    public bool SnmpEnabled { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Result of executing a Standard TCP/IP printer port creation, including verification status.
/// </summary>
public sealed record TcpIpPrinterPortCreationApplyResult
{
    public bool Success { get; init; }
    public required string PortName { get; init; }
    public TcpIpPrinterPortCreationReceipt? Receipt { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus => RemediationRollbackStatus.Unavailable;
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
    public bool CanRollback => false;
}

/// <summary>
/// Defines the contract for discovering Standard TCP/IP port monitor availability, planning, and creating TCP/IP printer ports on Windows.
/// </summary>
public interface ITcpIpPrinterPortCreationProvider
{
    Task<bool> IsStandardTcpIpMonitorAvailableAsync(CancellationToken cancellationToken = default);
    Task<TcpIpPrinterPortCreationPlan> PlanTcpIpPrinterPortCreationAsync(TcpIpPrinterPortCreationRequest request, CancellationToken cancellationToken = default);
    Task<TcpIpPrinterPortCreationApplyResult> ApplyTcpIpPrinterPortCreationAsync(TcpIpPrinterPortCreationPlan plan, CancellationToken cancellationToken = default);
}
