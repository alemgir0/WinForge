using System.Net;
using System.Net.Sockets;
using WinForge.Core.Network;
using WinForge.Core.Remediation;

namespace WinForge.Modules.Network;

public sealed class NetworkDnsRemediationService
{
    public const int MaxDnsServers = 4;

    private readonly INetworkDnsRemediationProvider _provider;

    public NetworkDnsRemediationService(INetworkDnsRemediationProvider provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
    }

    public static IReadOnlyList<string> ValidateRequest(
        DnsRemediationRequest request,
        out IReadOnlyList<string> normalizedServers)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = new List<string>();
        var servers = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (string.IsNullOrWhiteSpace(request.AdapterId))
            errors.Add("Adapter ID is required.");
        if (string.IsNullOrWhiteSpace(request.AdapterName))
            errors.Add("Adapter name is required.");

        IReadOnlyList<string> rawList = request.TargetDnsServers ?? [];
        if (request.Mode == DnsChangeMode.AutomaticDhcp)
        {
            if (rawList.Any(s => !string.IsNullOrWhiteSpace(s)))
                errors.Add("Target DNS servers must be empty when switching to Automatic (DHCP).");
        }
        else
        {
            var nonEmpty = rawList.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
            if (nonEmpty.Count == 0)
            {
                errors.Add("At least one valid IPv4 DNS server address is required for Static mode.");
            }
            else if (nonEmpty.Count > MaxDnsServers)
            {
                errors.Add($"At most {MaxDnsServers} IPv4 DNS server addresses may be configured.");
            }

            foreach (string raw in nonEmpty)
            {
                if (!IPAddress.TryParse(raw, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
                {
                    errors.Add($"'{raw}' is not a valid IPv4 address.");
                    continue;
                }

                if (IPAddress.IsLoopback(ip) ||
                    ip.Equals(IPAddress.Any) ||
                    ip.Equals(IPAddress.Broadcast) ||
                    IsMulticastOrLinkLocalOrReserved(ip))
                {
                    errors.Add($"IPv4 address '{ip}' is reserved/loopback/multicast and cannot be used as a DNS server.");
                    continue;
                }

                string canonical = ip.ToString();
                if (!seen.Add(canonical))
                {
                    errors.Add($"Duplicate DNS server '{canonical}' specified.");
                    continue;
                }

                servers.Add(canonical);
            }
        }

        normalizedServers = servers;
        return errors;
    }

    public async Task<DnsRemediationPlan> PlanAsync(
        DnsRemediationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> errors = ValidateRequest(request, out IReadOnlyList<string> normalizedServers);
        if (errors.Count > 0)
        {
            return new DnsRemediationPlan(
                AdapterId: request.AdapterId ?? "",
                AdapterName: request.AdapterName ?? "",
                Mode: request.Mode,
                TargetDnsServers: normalizedServers,
                CanApply: false,
                RequiresElevation: true,
                ValidationErrors: errors,
                PlanItems: [],
                BackupPreview: null,
                Summary: "DNS plan blocked due to validation error(s).");
        }

        var normalizedRequest = request with
        {
            AdapterId = request.AdapterId.Trim(),
            AdapterName = request.AdapterName.Trim(),
            TargetDnsServers = normalizedServers
        };

        try
        {
            return await _provider.PlanAsync(normalizedRequest, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DnsRemediationPlan(
                AdapterId: normalizedRequest.AdapterId,
                AdapterName: normalizedRequest.AdapterName,
                Mode: normalizedRequest.Mode,
                TargetDnsServers: normalizedRequest.TargetDnsServers,
                CanApply: false,
                RequiresElevation: true,
                ValidationErrors: [$"DNS planning failed: {ex.Message}"],
                PlanItems: [],
                BackupPreview: null,
                Summary: $"DNS planning failed: {ex.Message}");
        }
    }

    public async Task<DnsRemediationApplyResult> ApplyAsync(
        DnsRemediationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> requestErrors = ValidateRequest(
            new DnsRemediationRequest(plan.AdapterId, plan.AdapterName, plan.Mode, plan.TargetDnsServers),
            out IReadOnlyList<string> normalizedServers);

        if (!plan.CanApply || plan.ValidationErrors.Count > 0 || requestErrors.Count > 0)
        {
            var combinedErrors = plan.ValidationErrors.Concat(requestErrors).Distinct(StringComparer.Ordinal).ToList();
            string reason = combinedErrors.Count > 0
                ? string.Join(" ", combinedErrors)
                : plan.Summary;

            return new DnsRemediationApplyResult(
                ApiSucceeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                ObservedDnsServersAfter: [],
                ObservedDhcpDnsAfter: null,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                Backup: null,
                NativeExitCode: null,
                Summary: $"Refused to apply non-applicable DNS plan: {reason}",
                Diagnostics: [new NetworkInventoryDiagnostic("PlanNotApplicable", reason, plan.AdapterId)]);
        }

        DnsRemediationPlan normalizedPlan = plan with
        {
            AdapterId = plan.AdapterId.Trim(),
            AdapterName = plan.AdapterName.Trim(),
            TargetDnsServers = normalizedServers
        };

        try
        {
            return await _provider.ApplyAsync(normalizedPlan, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DnsRemediationApplyResult(
                ApiSucceeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                ObservedDnsServersAfter: [],
                ObservedDhcpDnsAfter: null,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                Backup: null,
                NativeExitCode: null,
                Summary: $"DNS apply failed: {ex.Message}",
                Diagnostics: [new NetworkInventoryDiagnostic("ProviderError", ex.Message, normalizedPlan.AdapterId, ex.HResult)]);
        }
    }

    public async Task<DnsRemediationRollbackResult> RollbackAsync(
        DnsConfigurationBackup backup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(backup.AdapterId) || string.IsNullOrWhiteSpace(backup.AdapterName))
        {
            return new DnsRemediationRollbackResult(
                ApiSucceeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                ObservedDnsServersAfter: [],
                ObservedDhcpDnsAfter: null,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                NativeExitCode: null,
                Summary: "Rollback failed: backup adapter identity is missing.",
                Diagnostics: [new NetworkInventoryDiagnostic("InvalidBackup", "AdapterId and AdapterName are required for rollback.")]);
        }

        DnsConfigurationBackup normalizedBackup = backup with
        {
            AdapterId = backup.AdapterId.Trim(),
            AdapterName = backup.AdapterName.Trim()
        };

        if (!backup.WasDhcpDns)
        {
            IReadOnlyList<string> backupErrors = ValidateRequest(
                new DnsRemediationRequest(normalizedBackup.AdapterId, normalizedBackup.AdapterName, DnsChangeMode.StaticServers, backup.PreviousDnsServers),
                out IReadOnlyList<string> normalizedServers);
            if (backupErrors.Count > 0)
            {
                string reason = string.Join(" ", backupErrors);
                return new DnsRemediationRollbackResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    NativeExitCode: null,
                    Summary: $"Rollback refused: {reason}",
                    Diagnostics: [new NetworkInventoryDiagnostic("InvalidBackup", reason, normalizedBackup.AdapterId)]);
            }

            normalizedBackup = normalizedBackup with { PreviousDnsServers = normalizedServers };
        }

        try
        {
            return await _provider.RollbackAsync(normalizedBackup, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DnsRemediationRollbackResult(
                ApiSucceeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                ObservedDnsServersAfter: [],
                ObservedDhcpDnsAfter: null,
                RollbackStatus: RemediationRollbackStatus.Failed,
                NativeExitCode: null,
                Summary: $"DNS rollback failed: {ex.Message}",
                Diagnostics: [new NetworkInventoryDiagnostic("ProviderError", ex.Message, normalizedBackup.AdapterId, ex.HResult)]);
        }
    }

    private static bool IsMulticastOrLinkLocalOrReserved(IPAddress ip)
    {
        byte[] bytes = ip.GetAddressBytes();
        // 0.0.0.0/8 ("this" network), 169.254.0.0/16 (APIPA), 224.0.0.0/4 (multicast/experimental)
        if (bytes[0] == 0)
            return true;
        if (bytes[0] == 169 && bytes[1] == 254)
            return true;
        if (bytes[0] >= 224)
            return true;
        return false;
    }
}
