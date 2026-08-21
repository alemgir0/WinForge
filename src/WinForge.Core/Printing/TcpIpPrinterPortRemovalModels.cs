using WinForge.Core.Remediation;

namespace WinForge.Core.Printing;

/// <summary>
/// Request parameters for removing an existing Windows Standard TCP/IP printer port.
/// </summary>
public sealed record TcpIpPrinterPortRemovalRequest
{
    public string PortName { get; init; } = string.Empty;
}

/// <summary>
/// Captured diagnostic configuration snapshot of a Standard TCP/IP port before removal.
/// Note: Automatic rollback is unsupported.
/// </summary>
public sealed record TcpIpPrinterPortRemovalSnapshot
{
    public string PortName { get; init; } = string.Empty;
    public string MonitorName { get; init; } = string.Empty;
    public string HostAddress { get; init; } = string.Empty;
    public string IPAddress { get; init; } = string.Empty;
    public uint Protocol { get; init; }
    public uint PortNumber { get; init; }
    public uint SNMPEnabled { get; init; }
    public bool ConfigReadSuccessfully { get; init; }
    public IReadOnlyList<string> UsingQueuesAtAnalyze { get; init; } = Array.Empty<string>();
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A read-only pre-execution remediation plan outlining the removal of a Standard TCP/IP printer port.
/// </summary>
public sealed record TcpIpPrinterPortRemovalPlan
{
    public string PortName { get; init; } = string.Empty;
    public bool PortExists { get; init; }
    public bool IsStandardTcpIpPort { get; init; }
    public string MonitorName { get; init; } = string.Empty;
    public bool IsInUse { get; init; }
    public IReadOnlyList<string> UsingQueues { get; init; } = Array.Empty<string>();
    public TcpIpPrinterPortRemovalSnapshot? EffectiveConfiguration { get; init; }
    public bool CanApply { get; init; }
    public IReadOnlyList<RemediationPlanItem> PlannedChanges { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Assessment { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Result of executing a Standard TCP/IP printer port removal.
/// </summary>
public sealed record TcpIpPrinterPortRemovalApplyResult
{
    public bool Success { get; init; }
    public required string PortName { get; init; }
    public bool DeleteReportedSuccess { get; init; }
    public bool DeleteVerified { get; init; }
    public TcpIpPrinterPortRemovalSnapshot? Snapshot { get; init; }
    public RemediationVerificationStatus VerificationStatus { get; init; } = RemediationVerificationStatus.NotRun;
    public RemediationRollbackStatus RollbackStatus => RemediationRollbackStatus.Unavailable;
    public bool CanRollback => false;
    public IReadOnlyList<RemediationPlanItem> VerificationDetails { get; init; } = Array.Empty<RemediationPlanItem>();
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Defines the contract for discovering, planning, and removing Windows Standard TCP/IP printer ports.
/// </summary>
public interface ITcpIpPrinterPortRemovalProvider
{
    Task<IReadOnlyList<ExistingPortInfo>> GetStandardTcpIpPortsAsync(CancellationToken cancellationToken = default);
    Task<TcpIpPrinterPortRemovalPlan> PlanTcpIpPrinterPortRemovalAsync(TcpIpPrinterPortRemovalRequest request, CancellationToken cancellationToken = default);
    Task<TcpIpPrinterPortRemovalApplyResult> ApplyTcpIpPrinterPortRemovalAsync(TcpIpPrinterPortRemovalPlan plan, CancellationToken cancellationToken = default);
}
