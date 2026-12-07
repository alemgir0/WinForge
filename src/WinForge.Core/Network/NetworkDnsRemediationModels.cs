using WinForge.Core.Remediation;

namespace WinForge.Core.Network;

public enum DnsChangeMode
{
    StaticServers = 0,
    AutomaticDhcp = 1
}

public sealed record DnsRemediationRequest(
    string AdapterId,
    string AdapterName,
    DnsChangeMode Mode,
    IReadOnlyList<string> TargetDnsServers);

public sealed record DnsConfigurationBackup(
    string AdapterId,
    string AdapterName,
    bool WasDhcpDns,
    IReadOnlyList<string> PreviousDnsServers,
    DateTimeOffset CapturedAtUtc);

public sealed record DnsRemediationPlan(
    string AdapterId,
    string AdapterName,
    DnsChangeMode Mode,
    IReadOnlyList<string> TargetDnsServers,
    bool CanApply,
    bool RequiresElevation,
    IReadOnlyList<string> ValidationErrors,
    IReadOnlyList<RemediationPlanItem> PlanItems,
    DnsConfigurationBackup? BackupPreview,
    string Summary);

public sealed record DnsRemediationApplyResult(
    bool ApiSucceeded,
    RemediationVerificationStatus VerificationStatus,
    IReadOnlyList<string> ObservedDnsServersAfter,
    bool? ObservedDhcpDnsAfter,
    RemediationRollbackStatus RollbackStatus,
    DnsConfigurationBackup? Backup,
    int? NativeExitCode,
    string Summary,
    IReadOnlyList<NetworkInventoryDiagnostic> Diagnostics);

public sealed record DnsRemediationRollbackResult(
    bool ApiSucceeded,
    RemediationVerificationStatus VerificationStatus,
    IReadOnlyList<string> ObservedDnsServersAfter,
    bool? ObservedDhcpDnsAfter,
    RemediationRollbackStatus RollbackStatus,
    int? NativeExitCode,
    string Summary,
    IReadOnlyList<NetworkInventoryDiagnostic> Diagnostics);

public interface INetworkDnsRemediationProvider
{
    Task<DnsRemediationPlan> PlanAsync(
        DnsRemediationRequest request,
        CancellationToken cancellationToken = default);

    Task<DnsRemediationApplyResult> ApplyAsync(
        DnsRemediationPlan plan,
        CancellationToken cancellationToken = default);

    Task<DnsRemediationRollbackResult> RollbackAsync(
        DnsConfigurationBackup backup,
        CancellationToken cancellationToken = default);
}
