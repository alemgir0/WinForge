using System.Net.NetworkInformation;
using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Network;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsNetworkProviderTests
{
    [Fact]
    public void ParseRegistryDnsSnapshot_StaticNameServerAndProfileFallback_ParsedCorrectly()
    {
        var primary = WindowsNetworkInventoryProvider.ParseRegistryDnsSnapshot(
            nameServer: "1.1.1.1, 9.9.9.9 1.1.1.1",
            profileNameServer: null,
            enableDhcp: 1);

        Assert.NotNull(primary);
        Assert.False(primary.IsDhcpDns);
        Assert.Equal(["1.1.1.1", "9.9.9.9"], primary.ConfiguredServers);

        var profileFallback = WindowsNetworkInventoryProvider.ParseRegistryDnsSnapshot(
            nameServer: "  ",
            profileNameServer: "8.8.8.8",
            enableDhcp: 0);

        Assert.NotNull(profileFallback);
        Assert.False(profileFallback.IsDhcpDns);
        Assert.Equal(["8.8.8.8"], profileFallback.ConfiguredServers);
    }

    [Fact]
    public void ParseRegistryDnsSnapshot_EnableDhcpZeroOrMissingWithEmptyServers_FailsClosedNull()
    {
        var snapshotZero = WindowsNetworkInventoryProvider.ParseRegistryDnsSnapshot(
            nameServer: "",
            profileNameServer: null,
            enableDhcp: 0);
        var snapshotMissing = WindowsNetworkInventoryProvider.ParseRegistryDnsSnapshot(
            nameServer: "",
            profileNameServer: null,
            enableDhcp: null);

        Assert.Null(snapshotZero);
        Assert.Null(snapshotMissing);
    }

    [Fact]
    public void ParseRegistryDnsSnapshot_EnableDhcpOneWithEmptyServers_ReturnsDhcpTrue()
    {
        var snapshot = WindowsNetworkInventoryProvider.ParseRegistryDnsSnapshot(
            nameServer: "",
            profileNameServer: "",
            enableDhcp: 1);

        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsDhcpDns);
        Assert.Empty(snapshot.ConfiguredServers);
    }

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("::1")]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("169.254.10.20")]
    [InlineData("224.0.0.251")]
    public void ValidateServers_StaticInvalidOrReservedAddresses_Rejected(string address)
    {
        IReadOnlyList<string> errors = WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.StaticServers,
            [address]);

        Assert.NotEmpty(errors);
    }

    [Fact]
    public void ValidateServers_DuplicateExcessAndDhcpWithServers_RejectedWhileValidStaticPasses()
    {
        Assert.NotEmpty(WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.StaticServers,
            ["1.1.1.1", "1.1.1.1"]));
        Assert.NotEmpty(WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.StaticServers,
            ["1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9"]));
        Assert.NotEmpty(WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.AutomaticDhcp,
            ["1.1.1.1"]));

        Assert.Empty(WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.AutomaticDhcp,
            []));
        Assert.Empty(WindowsNetworkDnsRemediationProvider.ValidateServers(
            DnsChangeMode.StaticServers,
            ["1.1.1.1", "9.9.9.9"]));
    }

    [Fact]
    public void VerifyTargetState_StaticRequiresObservedDhcpFalseForSucceeded()
    {
        Assert.Equal(
            RemediationVerificationStatus.Succeeded,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.StaticServers, ["1.1.1.1", "9.9.9.9"], ["1.1.1.1", "9.9.9.9"], observedDhcp: false));

        Assert.Equal(
            RemediationVerificationStatus.Partial,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.StaticServers, ["1.1.1.1", "9.9.9.9"], ["1.1.1.1", "9.9.9.9"], observedDhcp: null));

        Assert.Equal(
            RemediationVerificationStatus.Partial,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.StaticServers, ["1.1.1.1", "9.9.9.9"], ["1.1.1.1"], observedDhcp: false));

        Assert.Equal(
            RemediationVerificationStatus.Failed,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.StaticServers, ["1.1.1.1"], ["8.8.8.8"], observedDhcp: true));

        Assert.Equal(
            RemediationVerificationStatus.Succeeded,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.AutomaticDhcp, [], ["192.168.1.1"], observedDhcp: true));

        Assert.Equal(
            RemediationVerificationStatus.Failed,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(
                DnsChangeMode.AutomaticDhcp, [], [], observedDhcp: null));
    }

    [Fact]
    public async Task ApplyAndRollback_InvalidInputsOrPreCanceledToken_DoNotMutateOs()
    {
        var provider = new WindowsNetworkDnsRemediationProvider();

        var invalidPlan = new DnsRemediationPlan(
            "{NONEXISTENT}",
            "NoSuchAdapter",
            DnsChangeMode.StaticServers,
            ["127.0.0.1"],
            CanApply: true,
            RequiresElevation: true,
            ValidationErrors: [],
            PlanItems: [],
            BackupPreview: null,
            Summary: "Tampered");

        DnsRemediationApplyResult applyResult = await provider.ApplyAsync(invalidPlan);
        Assert.False(applyResult.ApiSucceeded);
        Assert.Equal(RemediationVerificationStatus.NotRun, applyResult.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);

        var invalidBackup = new DnsConfigurationBackup(
            "{NONEXISTENT}",
            "NoSuchAdapter",
            WasDhcpDns: false,
            PreviousDnsServers: [],
            CapturedAtUtc: DateTimeOffset.UtcNow);

        DnsRemediationRollbackResult rollbackResult = await provider.RollbackAsync(invalidBackup);
        Assert.False(rollbackResult.ApiSucceeded);
        Assert.Equal(RemediationRollbackStatus.Unavailable, rollbackResult.RollbackStatus);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.PlanAsync(new DnsRemediationRequest("{NONEXISTENT}", "NoSuchAdapter", DnsChangeMode.AutomaticDhcp, []), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.ApplyAsync(invalidPlan, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.RollbackAsync(invalidBackup, cts.Token));
    }

    [Fact]
    public async Task InventoryAndDiagnostics_PreCanceled_ThrowsOperationCanceledException()
    {
        var inventoryProvider = new WindowsNetworkInventoryProvider();
        var diagnosticsProvider = new WindowsNetworkDiagnosticsProvider();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => inventoryProvider.CollectAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("localhost", 443, IncludeTcpProbe: false, IncludePingProbe: false),
            cts.Token));
    }

    [Fact]
    public async Task DnsProvider_InvalidModeNonexistentAdapterAndCanApplyFalse_FailClosedAndCanonicalizeIpv4()
    {
        Assert.False(WindowsNetworkDnsRemediationProvider.TryNormalizeServers((DnsChangeMode)999, [], out _, out var modeErrors));
        Assert.NotEmpty(modeErrors);

        Assert.True(WindowsNetworkDnsRemediationProvider.TryNormalizeServers(
            DnsChangeMode.StaticServers,
            [" 001.001.001.001 ", "8.8.8.8"],
            out IReadOnlyList<string> canonical,
            out var validErrors));
        Assert.Empty(validErrors);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], canonical);

        var provider = new WindowsNetworkDnsRemediationProvider();

        DnsRemediationPlan missingPlan = await provider.PlanAsync(new DnsRemediationRequest(
            "{NONEXISTENT-ADAPTER}",
            "NonexistentAdapter",
            DnsChangeMode.StaticServers,
            ["1.1.1.1"]));
        Assert.False(missingPlan.CanApply);
        Assert.Null(missingPlan.BackupPreview);
        Assert.NotEmpty(missingPlan.ValidationErrors);

        var blockedValidServersPlan = new DnsRemediationPlan(
            "{NONEXISTENT-ADAPTER}",
            "NonexistentAdapter",
            DnsChangeMode.StaticServers,
            ["1.1.1.1"],
            CanApply: false,
            RequiresElevation: true,
            ValidationErrors: ["Blocked in test"],
            PlanItems: [],
            BackupPreview: null,
            Summary: "Blocked");
        DnsRemediationApplyResult refused = await provider.ApplyAsync(blockedValidServersPlan);
        Assert.False(refused.ApiSucceeded);
        Assert.Equal(RemediationVerificationStatus.NotRun, refused.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, refused.RollbackStatus);
        Assert.Contains(refused.Diagnostics, d => d.Code == "PlanNotApplicable");
    }

    [Fact]
    public void VerifyTargetState_CoversDhcpMismatchAndPartialStaticDns()
    {
        Assert.Equal(
            RemediationVerificationStatus.Failed,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(DnsChangeMode.AutomaticDhcp, [], ["1.1.1.1"], observedDhcp: false));
        Assert.Equal(
            RemediationVerificationStatus.Partial,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(DnsChangeMode.StaticServers, ["1.1.1.1", "9.9.9.9"], ["1.1.1.1"], observedDhcp: false));
        Assert.Equal(
            RemediationVerificationStatus.Partial,
            WindowsNetworkDnsRemediationProvider.VerifyTargetState(DnsChangeMode.StaticServers, ["1.1.1.1"], ["1.1.1.1"], observedDhcp: true));
    }

    [Fact]
    public async Task DiagnosticsProvider_ValidatesInputsAndHandlesMidFlightPingCancellation()
    {
        var diagnosticsProvider = new WindowsNetworkDiagnosticsProvider();

        NetworkDiagnosticReport blankHost = await diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("   ", 443, IncludeTcpProbe: false, IncludePingProbe: false));
        Assert.False(blankHost.DnsProbe.Succeeded);
        Assert.Contains(blankHost.Diagnostics, d => d.Code == "InvalidDiagnosticRequest");

        NetworkDiagnosticReport controlCharHost = await diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("local\nhost", 443, IncludeTcpProbe: false, IncludePingProbe: false));
        Assert.False(controlCharHost.DnsProbe.Succeeded);
        Assert.Contains(controlCharHost.Diagnostics, d => d.Code == "InvalidDiagnosticRequest");

        NetworkDiagnosticReport zeroPort = await diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("127.0.0.1", 0, IncludeTcpProbe: true, IncludePingProbe: false));
        Assert.NotNull(zeroPort.TcpProbe);
        Assert.False(zeroPort.TcpProbe!.Succeeded);
        Assert.Contains(zeroPort.Diagnostics, d => d.Code == "TcpProbeInvalidPort");

        NetworkDiagnosticReport hugePort = await diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("127.0.0.1", 70000, IncludeTcpProbe: true, IncludePingProbe: false));
        Assert.NotNull(hugePort.TcpProbe);
        Assert.False(hugePort.TcpProbe!.Succeeded);
        Assert.Contains(hugePort.Diagnostics, d => d.Code == "TcpProbeInvalidPort");

        // Mid-flight cancellation with IncludePingProbe enabled must cancel cleanly without ObjectDisposedException.
        using var pingCancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(25));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => diagnosticsProvider.RunDiagnosticsAsync(
            new NetworkDiagnosticRequest("192.0.2.1", 443, IncludeTcpProbe: false, IncludePingProbe: true, TimeoutMilliseconds: 5000),
            pingCancelCts.Token));
    }
}
