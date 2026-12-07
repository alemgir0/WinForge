using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using WinForge.Core.Network;

namespace WinForge.Platform.Windows.Network;

public sealed class WindowsNetworkDiagnosticsProvider : INetworkDiagnosticsProvider
{
    public const int MaxHostNameLength = 253;

    public async Task<NetworkDiagnosticReport> RunDiagnosticsAsync(
        NetworkDiagnosticRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        string host = (request.HostName ?? string.Empty).Trim();
        int boundedTimeoutMs = Math.Clamp(request.TimeoutMilliseconds, 100, 30_000);

        if (string.IsNullOrWhiteSpace(host) ||
            host.Length > MaxHostNameLength ||
            host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            string validationError = string.IsNullOrWhiteSpace(host)
                ? "Target hostname or IP address is required."
                : $"Target hostname '{host}' is malformed or exceeds {MaxHostNameLength} characters.";
            return new NetworkDiagnosticReport(
                HostName: host,
                ExecutedAtUtc: DateTimeOffset.UtcNow,
                DnsProbe: new DnsResolutionProbeResult(host, false, [], 0, validationError),
                TcpProbe: request.IncludeTcpProbe ? new TcpConnectivityProbeResult(host, request.Port, false, 0, null, validationError) : null,
                PingProbe: request.IncludePingProbe ? new PingProbeResult(host, false, null, null, null, validationError) : null,
                Diagnostics: [new NetworkInventoryDiagnostic("InvalidDiagnosticRequest", validationError)]);
        }

        var diagnostics = new List<NetworkInventoryDiagnostic>();
        DnsResolutionProbeResult dnsProbe = await RunDnsProbeAsync(host, boundedTimeoutMs, cancellationToken).ConfigureAwait(false);
        if (!dnsProbe.Succeeded && !string.IsNullOrWhiteSpace(dnsProbe.ErrorMessage))
        {
            diagnostics.Add(new NetworkInventoryDiagnostic("DnsResolutionFailed", dnsProbe.ErrorMessage));
        }

        TcpConnectivityProbeResult? tcpProbe = null;
        if (request.IncludeTcpProbe)
        {
            if (request.Port is < 1 or > 65535)
            {
                tcpProbe = new TcpConnectivityProbeResult(
                    host,
                    request.Port,
                    false,
                    0,
                    null,
                    $"TCP port {request.Port} is out of valid range (1-65535).");
                diagnostics.Add(new NetworkInventoryDiagnostic("TcpProbeInvalidPort", tcpProbe.ErrorMessage!));
            }
            else
            {
                tcpProbe = await RunTcpProbeAsync(host, request.Port, boundedTimeoutMs, cancellationToken)
                    .ConfigureAwait(false);
                if (!tcpProbe.Succeeded && !string.IsNullOrWhiteSpace(tcpProbe.ErrorMessage))
                {
                    diagnostics.Add(new NetworkInventoryDiagnostic("TcpProbeFailed", tcpProbe.ErrorMessage));
                }
            }
        }

        PingProbeResult? pingProbe = null;
        if (request.IncludePingProbe)
        {
            pingProbe = await RunPingProbeAsync(host, boundedTimeoutMs, cancellationToken)
                .ConfigureAwait(false);
            if (!pingProbe.Succeeded && !string.IsNullOrWhiteSpace(pingProbe.ErrorMessage))
            {
                diagnostics.Add(new NetworkInventoryDiagnostic("PingProbeFailed", pingProbe.ErrorMessage));
            }
        }

        return new NetworkDiagnosticReport(
            HostName: host,
            ExecutedAtUtc: DateTimeOffset.UtcNow,
            DnsProbe: dnsProbe,
            TcpProbe: tcpProbe,
            PingProbe: pingProbe,
            Diagnostics: diagnostics);
    }

    private static async Task<DnsResolutionProbeResult> RunDnsProbeAsync(
        string hostName,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(hostName, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return new DnsResolutionProbeResult(
                HostName: hostName,
                Succeeded: addresses.Length > 0,
                ResolvedAddresses: addresses.Select(a => a.ToString()).ToArray(),
                ElapsedMilliseconds: sw.ElapsedMilliseconds,
                ErrorMessage: addresses.Length == 0 ? "DNS lookup returned zero addresses." : null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new DnsResolutionProbeResult(hostName, false, [], sw.ElapsedMilliseconds, $"DNS resolution timed out after {timeoutMs} ms.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            sw.Stop();
            return new DnsResolutionProbeResult(hostName, false, [], sw.ElapsedMilliseconds, ex.Message);
        }
    }

    private static async Task<TcpConnectivityProbeResult> RunTcpProbeAsync(
        string hostName,
        int port,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeoutMs);

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(hostName, port, timeoutCts.Token).ConfigureAwait(false);
            sw.Stop();
            return new TcpConnectivityProbeResult(
                HostName: hostName,
                Port: port,
                Succeeded: true,
                ElapsedMilliseconds: sw.ElapsedMilliseconds,
                RemoteEndPoint: client.Client.RemoteEndPoint?.ToString());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            sw.Stop();
            return new TcpConnectivityProbeResult(hostName, port, false, sw.ElapsedMilliseconds, null, $"TCP connect timed out after {timeoutMs} ms.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SocketException or InvalidOperationException or ArgumentException)
        {
            sw.Stop();
            return new TcpConnectivityProbeResult(hostName, port, false, sw.ElapsedMilliseconds, null, ex.Message);
        }
    }

    private static async Task<PingProbeResult> RunPingProbeAsync(
        string hostName,
        int timeoutMs,
        CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            PingReply reply = await Task.Run(async () =>
            {
                var ping = new Ping();
                bool transferOwnershipToContinuation = false;
                try
                {
                    using CancellationTokenRegistration cancelReg = cancellationToken.Register(
                        static state => ((Ping)state!).SendAsyncCancel(),
                        ping);
                    Task<PingReply> sendTask = ping.SendPingAsync(hostName, timeoutMs);
                    try
                    {
                        return await sendTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        transferOwnershipToContinuation = true;
                        cancelReg.Dispose();
                        _ = sendTask.ContinueWith(
                            static (t, state) =>
                            {
                                _ = t.Exception;
                                ((Ping)state!).Dispose();
                            },
                            ping,
                            CancellationToken.None,
                            TaskContinuationOptions.ExecuteSynchronously,
                            TaskScheduler.Default);
                        throw;
                    }
                }
                finally
                {
                    if (!transferOwnershipToContinuation)
                        ping.Dispose();
                }
            }, cancellationToken).ConfigureAwait(false);

            bool ok = reply.Status == IPStatus.Success;
            return new PingProbeResult(
                HostName: hostName,
                Succeeded: ok,
                Status: reply.Status.ToString(),
                RoundtripMilliseconds: ok ? reply.RoundtripTime : null,
                Address: reply.Address?.ToString(),
                ErrorMessage: ok ? null : $"ICMP ping returned status '{reply.Status}'.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException or ArgumentException)
        {
            string message = ex.InnerException?.Message ?? ex.Message;
            return new PingProbeResult(hostName, false, null, null, null, message);
        }
    }
}
