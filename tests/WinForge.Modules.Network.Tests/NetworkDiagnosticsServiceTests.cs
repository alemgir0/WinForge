using WinForge.Core.Network;
using WinForge.Modules.Network;

namespace WinForge.Modules.Network.Tests;

public sealed class NetworkDiagnosticsServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("", 443, 3000)]
    [InlineData("bad host", 443, 3000)]
    [InlineData("example.com", 0, 3000)]
    [InlineData("example.com", 70000, 3000)]
    [InlineData("example.com", 443, 100)]
    public async Task RunAsync_InvalidParameters_BlocksWithoutCallingProvider(string host, int port, int timeout)
    {
        var provider = new RecordingDiagnosticsProvider();
        var service = new NetworkDiagnosticsService(provider, () => FixedNow);

        var report = await service.RunAsync(new NetworkDiagnosticRequest(host, port, timeout));

        Assert.False(provider.Called);
        Assert.False(report.DnsProbe.Succeeded);
        Assert.Contains(report.Diagnostics, d => d.Code == "InvalidDiagnosticRequest");
    }

    [Fact]
    public async Task RunAsync_ValidRequest_TrimsHostAndPreservesPartialProbeFailure()
    {
        var provider = new RecordingDiagnosticsProvider(new NetworkDiagnosticReport(
            "learn.microsoft.com",
            FixedNow,
            new DnsResolutionProbeResult("learn.microsoft.com", true, ["20.1.2.3"], 12),
            new TcpConnectivityProbeResult("learn.microsoft.com", 443, true, 25, "20.1.2.3:443"),
            new PingProbeResult("learn.microsoft.com", false, "TimedOut", null, null, "TimedOut"),
            [new NetworkInventoryDiagnostic("PingProbeFailed", "TimedOut")]));
        var service = new NetworkDiagnosticsService(provider, () => FixedNow);

        var report = await service.RunAsync(new NetworkDiagnosticRequest("  learn.microsoft.com  "));

        Assert.True(provider.Called);
        Assert.Equal("learn.microsoft.com", provider.LastHost);
        Assert.True(report.DnsProbe.Succeeded);
        Assert.True(report.TcpProbe?.Succeeded);
        Assert.False(report.PingProbe?.Succeeded);
        Assert.Single(report.Diagnostics);
    }

    [Fact]
    public async Task RunAsync_PropagatesCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var service = new NetworkDiagnosticsService(new RecordingDiagnosticsProvider());

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            service.RunAsync(new NetworkDiagnosticRequest("example.com"), cts.Token));
    }

    private sealed class RecordingDiagnosticsProvider(NetworkDiagnosticReport? report = null) : INetworkDiagnosticsProvider
    {
        public bool Called { get; private set; }
        public string? LastHost { get; private set; }

        public Task<NetworkDiagnosticReport> RunDiagnosticsAsync(NetworkDiagnosticRequest request, CancellationToken cancellationToken = default)
        {
            Called = true;
            LastHost = request.HostName;
            return Task.FromResult(report ?? new NetworkDiagnosticReport(
                request.HostName,
                FixedNow,
                new DnsResolutionProbeResult(request.HostName, true, ["1.1.1.1"], 5),
                null,
                null,
                []));
        }
    }
}
