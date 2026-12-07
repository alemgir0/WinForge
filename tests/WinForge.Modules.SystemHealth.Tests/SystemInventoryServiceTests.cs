using WinForge.Core.SystemHealth;
using WinForge.Modules.SystemHealth;

namespace WinForge.Modules.SystemHealth.Tests;

public sealed class SystemInventoryServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CollectAndQueryServices_FiltersDeterministicallyAndContainmentWorks()
    {
        var services = new[]
        {
            new WindowsServiceHealthInfo("Spooler", "Print Spooler", "Stopped", "Manual", null, true, false, "Not running"),
            new WindowsServiceHealthInfo("EventLog", "Windows Event Log", "Running", "Automatic", 1000, true, true),
            new WindowsServiceHealthInfo("Dnscache", "DNS Client", "Running", "Automatic", 1200, true, true)
        };
        var snapshot = new SystemInventorySnapshot(
            "TESTPC", "Windows 11", 26100, "Pro", "X64", "Ryzen", 8,
            16_000_000_000, 8_000_000_000, TimeSpan.FromHours(5), false,
            [], services, false, [], FixedNow);

        var service = new SystemInventoryService(new FakeInventoryProvider(_ => Task.FromResult(snapshot)), () => FixedNow);

        var collected = await service.CollectAsync();
        Assert.Equal("TESTPC", collected.MachineName);

        var unhealthy = service.QueryServices(collected.KeyServices, null, unhealthyOnly: true);
        Assert.Equal(["Spooler"], unhealthy.Select(s => s.ServiceName));

        var dns = service.QueryServices(collected.KeyServices, "dns", unhealthyOnly: false);
        Assert.Equal(["Dnscache"], dns.Select(s => s.ServiceName));
    }

    [Fact]
    public async Task CollectAsync_WhenProviderThrows_ReturnsPartialDiagnosticAndPropagatesCancellation()
    {
        var failing = new SystemInventoryService(
            new FakeInventoryProvider(_ => throw new InvalidOperationException("SCM error")),
            () => FixedNow);

        var res = await failing.CollectAsync();
        Assert.True(res.IsPartial);
        Assert.Contains(res.Diagnostics, d => d.Code == "InventoryCollectionFailed");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => failing.CollectAsync(cts.Token));
    }

    private sealed class FakeInventoryProvider(Func<CancellationToken, Task<SystemInventorySnapshot>> handler) : ISystemInventoryProvider
    {
        public Task<SystemInventorySnapshot> CollectAsync(CancellationToken cancellationToken = default) => handler(cancellationToken);
    }
}
