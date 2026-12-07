using WinForge.Core.Network;
using WinForge.Modules.Network;

namespace WinForge.Modules.Network.Tests;

public sealed class NetworkInventoryServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CollectAsync_SortsUpAdaptersFirstThenByName_AndPreservesDiagnostics()
    {
        var down = MakeAdapter("id-2", "Z-Down", isUp: false, ipv4: ["10.0.0.5"]);
        var upB = MakeAdapter("id-3", "Ethernet 2", isUp: true, ipv4: ["192.168.1.10"]);
        var upA = MakeAdapter("id-1", "Ethernet 1", isUp: true, ipv4: ["192.168.1.5"]);

        var provider = new FakeInventoryProvider(new NetworkInventoryResult(
            [down, upB, upA],
            IsPartial: true,
            [new NetworkInventoryDiagnostic("AdapterInspectionFailed", "Partial read warning", "id-2")],
            FixedNow));
        var service = new NetworkInventoryService(provider, () => FixedNow);

        var result = await service.CollectAsync();

        Assert.True(result.IsPartial);
        Assert.Single(result.Diagnostics);
        Assert.Equal(["Ethernet 1", "Ethernet 2", "Z-Down"], result.Adapters.Select(a => a.Name).ToArray());
    }

    [Fact]
    public async Task CollectAsync_ProviderThrows_ReturnsPartialErrorResultWithoutCrashing()
    {
        var provider = new ThrowingInventoryProvider(new InvalidOperationException("Adapter enumeration failed."));
        var service = new NetworkInventoryService(provider, () => FixedNow);

        var result = await service.CollectAsync();

        Assert.True(result.IsPartial);
        Assert.Empty(result.Adapters);
        Assert.Contains(result.Diagnostics, d => d.Code == "NetworkInventoryFailed");
    }

    [Fact]
    public async Task CollectAsync_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service = new NetworkInventoryService(new FakeInventoryProvider(new([], false, [], FixedNow)));

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.CollectAsync(cts.Token));
    }

    [Fact]
    public void Query_FiltersByOperationalStatusAndSearchTerm()
    {
        var adapters = new[]
        {
            MakeAdapter("1", "Wi-Fi", isUp: true, ipv4: ["192.168.50.20"], dns: ["1.1.1.1"]),
            MakeAdapter("2", "Ethernet", isUp: false, ipv4: ["10.10.0.4"], dns: ["9.9.9.9"])
        };
        var service = new NetworkInventoryService(new FakeInventoryProvider(new([], false, [], FixedNow)));

        Assert.Single(service.Query(adapters, null, NetworkAdapterFilterStatus.Up));
        Assert.Single(service.Query(adapters, null, NetworkAdapterFilterStatus.Down));
        Assert.Equal("Ethernet", Assert.Single(service.Query(adapters, "9.9.9.9", NetworkAdapterFilterStatus.All)).Name);
        Assert.Empty(service.Query(adapters, "1.1.1.1", NetworkAdapterFilterStatus.Down));
    }

    private static NetworkAdapterInfo MakeAdapter(
        string id,
        string name,
        bool isUp,
        string[] ipv4,
        string[]? dns = null) =>
        new(
            Id: id,
            Name: name,
            Description: $"{name} Adapter",
            InterfaceType: "Ethernet",
            OperationalStatus: isUp ? "Up" : "Down",
            IsUp: isUp,
            SpeedBitsPerSecond: 1_000_000_000,
            MacAddress: "00-11-22-33-44-55",
            IsDhcpDnsEnabled: true,
            IPv4Addresses: ipv4,
            IPv6Addresses: [],
            GatewayAddresses: [],
            DnsServerAddresses: dns ?? []);

    private sealed class FakeInventoryProvider(NetworkInventoryResult result) : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(result);
    }

    private sealed class ThrowingInventoryProvider(Exception ex) : INetworkInventoryProvider
    {
        public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<NetworkInventoryResult>(ex);
    }
}
