using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Security;

namespace WinForge.Platform.Windows.Network;

public sealed class WindowsNetworkDnsRemediationProvider : INetworkDnsRemediationProvider
{
    public const int MaxDnsServers = 4;
    private static readonly TimeSpan NetshTimeout = TimeSpan.FromSeconds(20);
    private static readonly string NetshPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.System),
        "netsh.exe");

    public Task<DnsRemediationPlan> PlanAsync(
        DnsRemediationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => PlanCore(request, cancellationToken), cancellationToken);
    }

    public async Task<DnsRemediationApplyResult> ApplyAsync(
        DnsRemediationPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        DnsConfigurationBackup? backup = null;
        IReadOnlyList<string> canonicalTargetServers = [];
        bool mutationLaunched = false;
        try
        {
            var validationErrors = new List<string>(plan.ValidationErrors);
            bool validServers = TryNormalizeServers(
                plan.Mode,
                plan.TargetDnsServers,
                out canonicalTargetServers,
                out IReadOnlyList<string> serverErrors);
            validationErrors.AddRange(serverErrors);

            if (!plan.CanApply || !validServers || validationErrors.Count > 0)
            {
                string reason = validationErrors.Count > 0
                    ? string.Join(" ", validationErrors.Distinct(StringComparer.Ordinal))
                    : plan.Summary;

                return new DnsRemediationApplyResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    Backup: null,
                    NativeExitCode: null,
                    Summary: $"DNS remediation refused: {reason}",
                    Diagnostics: [new NetworkInventoryDiagnostic("PlanNotApplicable", reason, plan.AdapterId)]);
            }

            if (!WindowsPrivilegeProbe.IsCurrentProcessAdministrator())
            {
                return new DnsRemediationApplyResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    Backup: null,
                    NativeExitCode: null,
                    Summary: "DNS remediation refused: Administrator privileges are required (no automatic elevation).",
                    Diagnostics: [new NetworkInventoryDiagnostic("ElevationRequired", "Administrator privileges are required.", plan.AdapterId)]);
            }

            NetworkInterface? adapter = FindAdapter(plan.AdapterId, plan.AdapterName);
            if (adapter is null)
            {
                return new DnsRemediationApplyResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    Backup: null,
                    NativeExitCode: null,
                    Summary: $"Adapter '{plan.AdapterName}' ({plan.AdapterId}) could not be found.",
                    Diagnostics: [new NetworkInventoryDiagnostic("AdapterNotFound", "Target network adapter is missing.", plan.AdapterId)]);
            }

            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                return new DnsRemediationApplyResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    Backup: null,
                    NativeExitCode: null,
                    Summary: $"DNS remediation refused: adapter '{adapter.Name}' ({adapter.NetworkInterfaceType}) is not eligible.",
                    Diagnostics: [new NetworkInventoryDiagnostic("AdapterIneligible", "Loopback and tunnel adapters are not eligible for DNS remediation.", adapter.Id)]);
            }

            backup = CaptureBackup(adapter);
            if (backup is null)
            {
                return new DnsRemediationApplyResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    Backup: null,
                    NativeExitCode: null,
                    Summary: "DNS remediation refused: current DNS configuration could not be safely verified for rollback.",
                    Diagnostics: [new NetworkInventoryDiagnostic("BackupCaptureFailed", "Fail-closed: registry/interface DNS state could not be confirmed before mutation.", adapter.Id)]);
            }

            mutationLaunched = true;
            (int exitCode, string output) = await ApplyDnsViaNetshAsync(
                adapter.Name,
                plan.Mode,
                canonicalTargetServers,
                cancellationToken).ConfigureAwait(false);

            bool apiSucceeded = exitCode == 0;
            (IReadOnlyList<string> observedDns, bool? observedDhcp) = ObserveIpv4Dns(adapter.Id);
            RemediationVerificationStatus verification = VerifyTargetState(plan.Mode, canonicalTargetServers, observedDns, observedDhcp);

            var diagnostics = new List<NetworkInventoryDiagnostic>();
            if (!apiSucceeded)
            {
                diagnostics.Add(new NetworkInventoryDiagnostic(
                    "NetshApplyFailed",
                    string.IsNullOrWhiteSpace(output) ? $"netsh.exe exited with code {exitCode}." : output.Trim(),
                    adapter.Id,
                    exitCode));
            }

            return new DnsRemediationApplyResult(
                ApiSucceeded: apiSucceeded,
                VerificationStatus: verification,
                ObservedDnsServersAfter: observedDns,
                ObservedDhcpDnsAfter: observedDhcp,
                RollbackStatus: RemediationRollbackStatus.Available,
                Backup: backup,
                NativeExitCode: exitCode,
                Summary: apiSucceeded
                    ? $"DNS update completed (exit 0); verification = {verification}."
                    : $"netsh.exe exited with code {exitCode}; verification = {verification}.",
                Diagnostics: diagnostics);
        }
        catch (OperationCanceledException) when (mutationLaunched && backup is not null)
        {
            (IReadOnlyList<string> observedDns, bool? observedDhcp) = ObserveIpv4Dns(plan.AdapterId);
            RemediationVerificationStatus observedVerification = VerifyTargetState(
                plan.Mode,
                canonicalTargetServers,
                observedDns,
                observedDhcp);
            if (observedVerification == RemediationVerificationStatus.Succeeded)
                observedVerification = RemediationVerificationStatus.Partial;

            return new DnsRemediationApplyResult(
                ApiSucceeded: false,
                VerificationStatus: observedVerification,
                ObservedDnsServersAfter: observedDns,
                ObservedDhcpDnsAfter: observedDhcp,
                RollbackStatus: RemediationRollbackStatus.Available,
                Backup: backup,
                NativeExitCode: -1,
                Summary: "DNS apply was canceled after netsh.exe launched; captured backup was preserved for rollback.",
                Diagnostics: [new NetworkInventoryDiagnostic("ApplyCanceled", "DNS apply was canceled after netsh.exe launched; captured backup was preserved for rollback.", plan.AdapterId)]);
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
                RollbackStatus: backup is null ? RemediationRollbackStatus.Unavailable : RemediationRollbackStatus.Available,
                Backup: backup,
                NativeExitCode: null,
                Summary: $"DNS remediation failed unexpectedly: {ex.Message}",
                Diagnostics: [new NetworkInventoryDiagnostic("ProviderError", ex.Message, plan.AdapterId, ex.HResult)]);
        }
    }

    public async Task<DnsRemediationRollbackResult> RollbackAsync(
        DnsConfigurationBackup backup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            DnsChangeMode targetMode = backup.WasDhcpDns ? DnsChangeMode.AutomaticDhcp : DnsChangeMode.StaticServers;
            IReadOnlyList<string> canonicalRollbackServers = [];
            if (!backup.WasDhcpDns &&
                !TryNormalizeServers(DnsChangeMode.StaticServers, backup.PreviousDnsServers, out canonicalRollbackServers, out IReadOnlyList<string> serverErrors))
            {
                string reason = string.Join(" ", serverErrors);
                return new DnsRemediationRollbackResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    NativeExitCode: null,
                    Summary: $"DNS rollback refused: {reason}",
                    Diagnostics: [new NetworkInventoryDiagnostic("InvalidBackup", reason, backup.AdapterId)]);
            }

            if (!WindowsPrivilegeProbe.IsCurrentProcessAdministrator())
            {
                return new DnsRemediationRollbackResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Failed,
                    NativeExitCode: null,
                    Summary: "DNS rollback refused: Administrator privileges are required.",
                    Diagnostics: [new NetworkInventoryDiagnostic("ElevationRequired", "Administrator privileges are required.", backup.AdapterId)]);
            }

            NetworkInterface? adapter = FindAdapter(backup.AdapterId, backup.AdapterName);
            if (adapter is null)
            {
                return new DnsRemediationRollbackResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Failed,
                    NativeExitCode: null,
                    Summary: $"Rollback failed: adapter '{backup.AdapterName}' could not be found.",
                    Diagnostics: [new NetworkInventoryDiagnostic("AdapterNotFound", "Target adapter is missing.", backup.AdapterId)]);
            }

            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                return new DnsRemediationRollbackResult(
                    ApiSucceeded: false,
                    VerificationStatus: RemediationVerificationStatus.NotRun,
                    ObservedDnsServersAfter: [],
                    ObservedDhcpDnsAfter: null,
                    RollbackStatus: RemediationRollbackStatus.Unavailable,
                    NativeExitCode: null,
                    Summary: $"DNS rollback refused: adapter '{adapter.Name}' ({adapter.NetworkInterfaceType}) is not eligible.",
                    Diagnostics: [new NetworkInventoryDiagnostic("AdapterIneligible", "Loopback and tunnel adapters are not eligible for DNS remediation.", adapter.Id)]);
            }

            (int exitCode, string output) = await ApplyDnsViaNetshAsync(
                adapter.Name,
                targetMode,
                canonicalRollbackServers,
                cancellationToken).ConfigureAwait(false);

            bool apiSucceeded = exitCode == 0;
            (IReadOnlyList<string> observedDns, bool? observedDhcp) = ObserveIpv4Dns(adapter.Id);
            RemediationVerificationStatus verification = VerifyTargetState(targetMode, canonicalRollbackServers, observedDns, observedDhcp);
            RemediationRollbackStatus rollbackStatus = verification switch
            {
                RemediationVerificationStatus.Succeeded => RemediationRollbackStatus.Succeeded,
                RemediationVerificationStatus.Partial => RemediationRollbackStatus.Partial,
                _ => RemediationRollbackStatus.Failed
            };

            var diagnostics = new List<NetworkInventoryDiagnostic>();
            if (!apiSucceeded)
            {
                diagnostics.Add(new NetworkInventoryDiagnostic(
                    "NetshRollbackFailed",
                    string.IsNullOrWhiteSpace(output) ? $"netsh.exe exited with code {exitCode}." : output.Trim(),
                    adapter.Id,
                    exitCode));
            }

            return new DnsRemediationRollbackResult(
                ApiSucceeded: apiSucceeded,
                VerificationStatus: verification,
                ObservedDnsServersAfter: observedDns,
                ObservedDhcpDnsAfter: observedDhcp,
                RollbackStatus: rollbackStatus,
                NativeExitCode: exitCode,
                Summary: $"DNS rollback completed with status {rollbackStatus} (verification = {verification}).",
                Diagnostics: diagnostics);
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
                Summary: $"DNS rollback failed unexpectedly: {ex.Message}",
                Diagnostics: [new NetworkInventoryDiagnostic("ProviderError", ex.Message, backup.AdapterId, ex.HResult)]);
        }
    }

    internal static IReadOnlyList<string> ValidateServers(DnsChangeMode mode, IReadOnlyList<string>? servers)
    {
        TryNormalizeServers(mode, servers, out _, out IReadOnlyList<string> errors);
        return errors;
    }

    internal static bool TryNormalizeServers(
        DnsChangeMode mode,
        IReadOnlyList<string>? servers,
        out IReadOnlyList<string> canonicalServers,
        out IReadOnlyList<string> errors)
    {
        var errorList = new List<string>();
        var canonicalList = new List<string>();
        IReadOnlyList<string> rawList = servers ?? [];

        if (!Enum.IsDefined(mode))
        {
            errorList.Add($"Unsupported DNS change mode '{mode}'.");
            canonicalServers = [];
            errors = errorList;
            return false;
        }

        if (mode == DnsChangeMode.AutomaticDhcp)
        {
            if (rawList.Any(s => !string.IsNullOrWhiteSpace(s)))
                errorList.Add("Target DNS servers must be empty when switching to Automatic (DHCP).");
            canonicalServers = [];
            errors = errorList;
            return errorList.Count == 0;
        }

        var nonEmpty = rawList.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (nonEmpty.Count == 0)
        {
            errorList.Add("At least one valid IPv4 DNS server address is required for Static mode.");
            canonicalServers = [];
            errors = errorList;
            return false;
        }

        if (nonEmpty.Count > MaxDnsServers)
        {
            errorList.Add($"At most {MaxDnsServers} IPv4 DNS server addresses may be configured.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string raw in nonEmpty)
        {
            if (!IPAddress.TryParse(raw, out IPAddress? ip) || ip.AddressFamily != AddressFamily.InterNetwork)
            {
                errorList.Add($"'{raw}' is not a valid IPv4 address.");
                continue;
            }

            byte[] bytes = ip.GetAddressBytes();
            if (IPAddress.IsLoopback(ip) ||
                ip.Equals(IPAddress.Any) ||
                ip.Equals(IPAddress.Broadcast) ||
                bytes[0] == 0 ||
                (bytes[0] == 169 && bytes[1] == 254) ||
                bytes[0] >= 224)
            {
                errorList.Add($"IPv4 address '{ip}' is reserved/loopback/multicast and cannot be used as a DNS server.");
                continue;
            }

            string canonical = ip.ToString();
            if (!seen.Add(canonical))
            {
                errorList.Add($"Duplicate DNS server '{canonical}' specified.");
                continue;
            }

            canonicalList.Add(canonical);
        }

        canonicalServers = errorList.Count == 0 ? canonicalList : [];
        errors = errorList;
        return errorList.Count == 0;
    }

    private static DnsRemediationPlan PlanCore(DnsRemediationRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            var validationErrors = new List<string>();
            TryNormalizeServers(
                request.Mode,
                request.TargetDnsServers,
                out IReadOnlyList<string> canonicalTargets,
                out IReadOnlyList<string> serverErrors);
            validationErrors.AddRange(serverErrors);

            NetworkInterface? adapter = FindAdapter(request.AdapterId, request.AdapterName);
            bool isAdmin = WindowsPrivilegeProbe.IsCurrentProcessAdministrator();

            if (adapter is null)
            {
                validationErrors.Add($"Network adapter '{request.AdapterName}' ({request.AdapterId}) was not found.");
                return new DnsRemediationPlan(
                    request.AdapterId, request.AdapterName, request.Mode, request.TargetDnsServers,
                    CanApply: false, RequiresElevation: true, ValidationErrors: validationErrors,
                    PlanItems: [], BackupPreview: null, Summary: string.Join(" ", validationErrors));
            }

            if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
            {
                validationErrors.Add($"Adapter '{adapter.Name}' ({adapter.NetworkInterfaceType}) is not eligible for DNS remediation.");
            }

            if (!isAdmin)
            {
                validationErrors.Add("Administrator privileges are required to apply DNS configuration changes (auto-elevation is disabled).");
            }

            DnsConfigurationBackup? backupPreview = CaptureBackup(adapter);
            if (backupPreview is null)
            {
                validationErrors.Add("Current IPv4 DNS state could not be confirmed from registry/interface (fail-closed; backup unavailable).");
            }

            string currentModeLabel = backupPreview is null
                ? "(unknown / unverified)"
                : (backupPreview.WasDhcpDns ? "Automatic (DHCP)" : "Static");
            string targetModeLabel = request.Mode == DnsChangeMode.AutomaticDhcp ? "Automatic (DHCP)" : "Static";
            string currentServersLabel = backupPreview is null
                ? "(unavailable)"
                : (backupPreview.PreviousDnsServers.Count == 0
                    ? "(none)"
                    : string.Join(", ", backupPreview.PreviousDnsServers));
            IReadOnlyList<string> effectiveTargets = canonicalTargets.Count > 0 ? canonicalTargets : request.TargetDnsServers;
            string targetServersLabel = request.Mode == DnsChangeMode.AutomaticDhcp
                ? "(DHCP assigned)"
                : string.Join(", ", effectiveTargets);

            bool modeChanged = backupPreview is not null && backupPreview.WasDhcpDns != (request.Mode == DnsChangeMode.AutomaticDhcp);
            bool serversChanged = backupPreview is not null && request.Mode == DnsChangeMode.StaticServers &&
                !backupPreview.PreviousDnsServers.SequenceEqual(effectiveTargets, StringComparer.OrdinalIgnoreCase);

            IReadOnlyList<RemediationPlanItem> items =
            [
                new RemediationPlanItem
                {
                    Layer = "IPv4 DNS",
                    SettingName = "DNS Assignment Mode",
                    CurrentValue = currentModeLabel,
                    TargetValue = targetModeLabel,
                    Action = modeChanged ? RemediationAction.Update : RemediationAction.Preserve
                },
                new RemediationPlanItem
                {
                    Layer = "IPv4 DNS",
                    SettingName = "DNS Server List",
                    CurrentValue = currentServersLabel,
                    TargetValue = targetServersLabel,
                    Action = (modeChanged || serversChanged) ? RemediationAction.Update : RemediationAction.Preserve
                }
            ];

            bool canApply = validationErrors.Count == 0;
            string summary = canApply
                ? $"Ready to apply {targetModeLabel} DNS plan on '{adapter.Name}'."
                : string.Join(" ", validationErrors);

            return new DnsRemediationPlan(
                AdapterId: adapter.Id,
                AdapterName: adapter.Name,
                Mode: request.Mode,
                TargetDnsServers: effectiveTargets,
                CanApply: canApply,
                RequiresElevation: true,
                ValidationErrors: validationErrors,
                PlanItems: items,
                BackupPreview: backupPreview,
                Summary: summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new DnsRemediationPlan(
                AdapterId: request.AdapterId,
                AdapterName: request.AdapterName,
                Mode: request.Mode,
                TargetDnsServers: request.TargetDnsServers,
                CanApply: false,
                RequiresElevation: true,
                ValidationErrors: [$"Failed to plan DNS change: {ex.Message}"],
                PlanItems: [],
                BackupPreview: null,
                Summary: $"Failed to plan DNS change: {ex.Message}");
        }
    }

    private static async Task<(int ExitCode, string Output)> ApplyDnsViaNetshAsync(
        string adapterName,
        DnsChangeMode mode,
        IReadOnlyList<string> servers,
        CancellationToken cancellationToken)
    {
        if (mode == DnsChangeMode.AutomaticDhcp)
        {
            return await RunNetshAsync(
                ["interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=dhcp"],
                cancellationToken).ConfigureAwait(false);
        }

        if (servers.Count == 0)
            return (-1, "No target static DNS servers supplied.");

        (int firstExit, string firstOutput) = await RunNetshAsync(
            ["interface", "ipv4", "set", "dnsservers", $"name={adapterName}", "source=static", $"address={servers[0]}", "register=primary", "validate=no"],
            cancellationToken).ConfigureAwait(false);

        if (firstExit != 0)
            return (firstExit, firstOutput);

        for (int index = 1; index < servers.Count; index++)
        {
            // Once primary set dnsservers has already mutated OS DNS, finish adding secondary servers
            // with per-step NetshTimeout instead of throwing OperationCanceledException and discarding backup.
            (int addExit, string addOutput) = await RunNetshAsync(
                ["interface", "ipv4", "add", "dnsservers", $"name={adapterName}", $"address={servers[index]}", $"index={index + 1}", "validate=no"],
                CancellationToken.None).ConfigureAwait(false);
            if (addExit != 0)
                return (addExit, addOutput);
        }

        return (0, "");
    }

    private static async Task<(int ExitCode, string Output)> RunNetshAsync(
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = NetshPath,
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in arguments)
            startInfo.ArgumentList.Add(arg);

        using var proc = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start netsh.exe.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(NetshTimeout);

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            return (proc.ExitCode, CombineNetshOutput(stdout, stderr));
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort process cleanup.
            }

            try
            {
                await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            }
            catch
            {
                // Observe background reader tasks to avoid unobserved exceptions after process kill.
            }

            if (cancellationToken.IsCancellationRequested)
                throw;

            return (-1, $"netsh.exe timed out after {(int)NetshTimeout.TotalSeconds} seconds.");
        }
    }

    private static string CombineNetshOutput(string stdout, string stderr)
    {
        string err = stderr.Trim();
        string std = stdout.Trim();
        if (err.Length > 0 && std.Length > 0)
            return $"{err} | {std}";
        return err.Length > 0 ? err : std;
    }

    private static NetworkInterface? FindAdapter(string adapterId, string adapterName)
    {
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(ni =>
            string.Equals(ni.Id, adapterId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(ni.Name, adapterName, StringComparison.OrdinalIgnoreCase));
    }

    internal static DnsConfigurationBackup? CaptureBackup(NetworkInterface adapter)
    {
        WindowsNetworkInventoryProvider.RegistryDnsSnapshot? snapshot =
            WindowsNetworkInventoryProvider.TryReadRegistryDnsSnapshot(adapter.Id);
        if (snapshot is null)
            return null;

        string[] liveServers = adapter.GetIPProperties().DnsAddresses
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.ToString())
            .ToArray();

        IReadOnlyList<string> previousServers = snapshot.IsDhcpDns
            ? liveServers
            : (snapshot.ConfiguredServers.Count > 0 ? snapshot.ConfiguredServers : liveServers);

        if (!snapshot.IsDhcpDns)
        {
            if (previousServers.Count == 0 ||
                !TryNormalizeServers(DnsChangeMode.StaticServers, previousServers, out IReadOnlyList<string> canonicalPrevious, out _))
            {
                return null;
            }

            previousServers = canonicalPrevious;
        }

        return new DnsConfigurationBackup(
            AdapterId: adapter.Id,
            AdapterName: adapter.Name,
            WasDhcpDns: snapshot.IsDhcpDns,
            PreviousDnsServers: previousServers,
            CapturedAtUtc: DateTimeOffset.UtcNow);
    }

    private static (IReadOnlyList<string> Servers, bool? IsDhcp) ObserveIpv4Dns(string adapterId)
    {
        NetworkInterface? adapter = NetworkInterface.GetAllNetworkInterfaces()
            .FirstOrDefault(ni => string.Equals(ni.Id, adapterId, StringComparison.OrdinalIgnoreCase));
        if (adapter is null)
            return ([], null);

        string[] liveServers = adapter.GetIPProperties().DnsAddresses
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => a.ToString())
            .ToArray();

        WindowsNetworkInventoryProvider.RegistryDnsSnapshot? snapshot =
            WindowsNetworkInventoryProvider.TryReadRegistryDnsSnapshot(adapter.Id);
        if (snapshot is null)
            return (liveServers, null);

        IReadOnlyList<string> observed = snapshot.IsDhcpDns
            ? liveServers
            : (liveServers.Length > 0 ? liveServers : snapshot.ConfiguredServers);

        return (observed, snapshot.IsDhcpDns);
    }

    internal static RemediationVerificationStatus VerifyTargetState(
        DnsChangeMode targetMode,
        IReadOnlyList<string> targetServers,
        IReadOnlyList<string> observedServers,
        bool? observedDhcp)
    {
        if (targetMode == DnsChangeMode.AutomaticDhcp)
        {
            return observedDhcp == true
                ? RemediationVerificationStatus.Succeeded
                : RemediationVerificationStatus.Failed;
        }

        bool serversMatch = observedServers.SequenceEqual(targetServers, StringComparer.OrdinalIgnoreCase);
        if (serversMatch && observedDhcp == false)
            return RemediationVerificationStatus.Succeeded;
        if (serversMatch || targetServers.Any(t => observedServers.Contains(t, StringComparer.OrdinalIgnoreCase)))
            return RemediationVerificationStatus.Partial;
        return RemediationVerificationStatus.Failed;
    }
}
