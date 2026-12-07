namespace WinForge.Core.Network;

public sealed record DnsResolutionProbeResult(
    string HostName,
    bool Succeeded,
    IReadOnlyList<string> ResolvedAddresses,
    long ElapsedMilliseconds,
    string? ErrorMessage = null);

public sealed record TcpConnectivityProbeResult(
    string HostName,
    int Port,
    bool Succeeded,
    long ElapsedMilliseconds,
    string? RemoteEndPoint = null,
    string? ErrorMessage = null);

public sealed record PingProbeResult(
    string HostName,
    bool Succeeded,
    string? Status,
    long? RoundtripMilliseconds,
    string? Address = null,
    string? ErrorMessage = null);

public sealed record NetworkDiagnosticRequest(
    string HostName,
    int Port = 443,
    int TimeoutMilliseconds = 3000,
    bool IncludeTcpProbe = true,
    bool IncludePingProbe = true);

public sealed record NetworkDiagnosticReport(
    string HostName,
    DateTimeOffset ExecutedAtUtc,
    DnsResolutionProbeResult DnsProbe,
    TcpConnectivityProbeResult? TcpProbe,
    PingProbeResult? PingProbe,
    IReadOnlyList<NetworkInventoryDiagnostic> Diagnostics);

public interface INetworkDiagnosticsProvider
{
    Task<NetworkDiagnosticReport> RunDiagnosticsAsync(
        NetworkDiagnosticRequest request,
        CancellationToken cancellationToken = default);
}
