using WinForge.Core.Network;
using WinForge.Core.Remediation;
using WinForge.Modules.Network;

namespace WinForge.Modules.Network.Tests;

public sealed class NetworkDnsRemediationServiceTests
{
    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("::1")]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("255.255.255.255")]
    [InlineData("169.254.1.1")]
    [InlineData("224.0.0.1")]
    public async Task PlanAsync_InvalidOrReservedDnsServer_ReturnsNonApplicablePlanWithoutCallingProvider(string badIp)
    {
        var provider = new FakeDnsProvider();
        var service = new NetworkDnsRemediationService(provider);

        var plan = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.StaticServers, [badIp]));

        Assert.False(provider.PlanCalled);
        Assert.False(plan.CanApply);
        Assert.NotEmpty(plan.ValidationErrors);
    }

    [Fact]
    public async Task PlanAsync_DuplicateOrTooManyServersOrDhcpWithServers_Rejected()
    {
        var provider = new FakeDnsProvider();
        var service = new NetworkDnsRemediationService(provider);

        var dupPlan = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.StaticServers, ["1.1.1.1", "1.1.1.1"]));
        Assert.False(dupPlan.CanApply);

        var tooManyPlan = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.StaticServers, ["1.1.1.1", "1.0.0.1", "8.8.8.8", "8.8.4.4", "9.9.9.9"]));
        Assert.False(tooManyPlan.CanApply);

        var dhcpWithServers = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.AutomaticDhcp, ["1.1.1.1"]));
        Assert.False(dhcpWithServers.CanApply);
        Assert.False(provider.PlanCalled);
    }

    [Fact]
    public async Task ApplyAsync_NonApplicablePlan_IsRefusedWithoutCallingProvider()
    {
        var provider = new FakeDnsProvider();
        var service = new NetworkDnsRemediationService(provider);
        var blockedPlan = new DnsRemediationPlan("{GUID}", "Ethernet", DnsChangeMode.StaticServers, ["1.1.1.1"], false, true, ["Elevation required."], [], null, "Blocked");

        var result = await service.ApplyAsync(blockedPlan);

        Assert.False(provider.ApplyCalled);
        Assert.False(result.ApiSucceeded);
        Assert.Equal(RemediationVerificationStatus.NotRun, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
    }

    [Fact]
    public async Task PlanApplyAndRollback_SeparatesApiResultFromObservedVerification()
    {
        var provider = new FakeDnsProvider();
        var service = new NetworkDnsRemediationService(provider);

        var plan = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.StaticServers, ["1.1.1.1", "9.9.9.9"]));
        Assert.True(plan.CanApply);

        var applyResult = await service.ApplyAsync(plan);
        Assert.True(provider.ApplyCalled);
        Assert.True(applyResult.ApiSucceeded);
        Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
        Assert.Equal(["1.1.1.1", "9.9.9.9"], applyResult.ObservedDnsServersAfter);
        Assert.NotNull(applyResult.Backup);

        var rollbackResult = await service.RollbackAsync(applyResult.Backup!);
        Assert.True(provider.RollbackCalled);
        Assert.True(rollbackResult.ApiSucceeded);
        Assert.Equal(RemediationRollbackStatus.Succeeded, rollbackResult.RollbackStatus);
    }

    [Fact]
    public async Task ApplyAndRollback_InvalidServersInForgedPlanOrStaticBackup_RefusedWithoutCallingProvider()
    {
        var provider = new FakeDnsProvider();
        var service = new NetworkDnsRemediationService(provider);

        var forgedPlan = new DnsRemediationPlan(
            "{GUID}", "Ethernet", DnsChangeMode.StaticServers, ["127.0.0.1"],
            CanApply: true, RequiresElevation: true, ValidationErrors: [], PlanItems: [], BackupPreview: null, Summary: "Forged");
        var applyResult = await service.ApplyAsync(forgedPlan);
        Assert.False(provider.ApplyCalled);
        Assert.False(applyResult.ApiSucceeded);
        Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);

        var invalidStaticBackup = new DnsConfigurationBackup("{GUID}", "Ethernet", WasDhcpDns: false, PreviousDnsServers: [], CapturedAtUtc: DateTimeOffset.UtcNow);
        var rollbackResult = await service.RollbackAsync(invalidStaticBackup);
        Assert.False(provider.RollbackCalled);
        Assert.False(rollbackResult.ApiSucceeded);
        Assert.Equal(RemediationRollbackStatus.Unavailable, rollbackResult.RollbackStatus);
    }

    [Fact]
    public async Task PlanApplyRollback_WhenProviderThrows_ReturnsBoundedFailureAndPreservesCancellation()
    {
        var service = new NetworkDnsRemediationService(new ThrowingDnsProvider());

        var plan = await service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.AutomaticDhcp, []));
        Assert.False(plan.CanApply);
        Assert.NotEmpty(plan.ValidationErrors);

        var forgedPlan = new DnsRemediationPlan(
            "{GUID}", "Ethernet", DnsChangeMode.AutomaticDhcp, [],
            CanApply: true, RequiresElevation: true, ValidationErrors: [], PlanItems: [], BackupPreview: null, Summary: "Ready");
        var apply = await service.ApplyAsync(forgedPlan);
        Assert.False(apply.ApiSucceeded);
        Assert.Contains(apply.Diagnostics, d => d.Code == "ProviderError");

        var rollback = await service.RollbackAsync(new DnsConfigurationBackup("{GUID}", "Ethernet", WasDhcpDns: true, [], DateTimeOffset.UtcNow));
        Assert.False(rollback.ApiSucceeded);
        Assert.Equal(RemediationRollbackStatus.Failed, rollback.RollbackStatus);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => service.PlanAsync(new DnsRemediationRequest("{GUID}", "Ethernet", DnsChangeMode.AutomaticDhcp, []), cts.Token));
    }

    private sealed class ThrowingDnsProvider : INetworkDnsRemediationProvider
    {
        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated plan failure.");

        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated apply failure.");

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Simulated rollback failure.");
    }

    private sealed class FakeDnsProvider : INetworkDnsRemediationProvider
    {
        public bool PlanCalled { get; private set; }
        public bool ApplyCalled { get; private set; }
        public bool RollbackCalled { get; private set; }

        public Task<DnsRemediationPlan> PlanAsync(DnsRemediationRequest request, CancellationToken cancellationToken = default)
        {
            PlanCalled = true;
            var backup = new DnsConfigurationBackup(request.AdapterId, request.AdapterName, true, [], DateTimeOffset.UtcNow);
            return Task.FromResult(new DnsRemediationPlan(
                request.AdapterId, request.AdapterName, request.Mode, request.TargetDnsServers,
                CanApply: true, RequiresElevation: true, ValidationErrors: [],
                PlanItems: [new RemediationPlanItem { Layer = "IPv4 DNS", SettingName = "DNS Server List", CurrentValue = "(none)", TargetValue = string.Join(", ", request.TargetDnsServers), Action = RemediationAction.Update }],
                BackupPreview: backup,
                Summary: "Ready"));
        }

        public Task<DnsRemediationApplyResult> ApplyAsync(DnsRemediationPlan plan, CancellationToken cancellationToken = default)
        {
            ApplyCalled = true;
            return Task.FromResult(new DnsRemediationApplyResult(
                true, RemediationVerificationStatus.Succeeded, plan.TargetDnsServers, false,
                RemediationRollbackStatus.Available, plan.BackupPreview, 0, "Applied", []));
        }

        public Task<DnsRemediationRollbackResult> RollbackAsync(DnsConfigurationBackup backup, CancellationToken cancellationToken = default)
        {
            RollbackCalled = true;
            return Task.FromResult(new DnsRemediationRollbackResult(
                true, RemediationVerificationStatus.Succeeded, backup.PreviousDnsServers, backup.WasDhcpDns,
                RemediationRollbackStatus.Succeeded, 0, "Rolled back", []));
        }
    }
}
