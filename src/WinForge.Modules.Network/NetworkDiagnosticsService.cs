using WinForge.Core.Network;

namespace WinForge.Modules.Network;

public sealed class NetworkDiagnosticsService
{
    public const int MinPort = 1;
    public const int MaxPort = 65535;
    public const int MinTimeoutMilliseconds = 200;
    public const int MaxTimeoutMilliseconds = 15000;
    public const int MaxHostNameLength = 253;

    private readonly INetworkDiagnosticsProvider _provider;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public NetworkDiagnosticsService(
        INetworkDiagnosticsProvider provider,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public static IReadOnlyList<string> ValidateRequest(NetworkDiagnosticRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = new List<string>();
        string trimmedHost = (request.HostName ?? "").Trim();

        if (string.IsNullOrWhiteSpace(trimmedHost))
        {
            errors.Add("Target hostname or IP address is required.");
        }
        else
        {
            if (trimmedHost.Length > MaxHostNameLength)
                errors.Add($"Target hostname exceeds {MaxHostNameLength} characters.");
            if (trimmedHost.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
                errors.Add("Target hostname must not contain whitespace or control characters.");
        }

        if (request.Port is < MinPort or > MaxPort)
            errors.Add($"TCP port must be between {MinPort} and {MaxPort}.");

        if (request.TimeoutMilliseconds is < MinTimeoutMilliseconds or > MaxTimeoutMilliseconds)
            errors.Add($"Probe timeout must be between {MinTimeoutMilliseconds} and {MaxTimeoutMilliseconds} ms.");

        return errors;
    }

    public async Task<NetworkDiagnosticReport> RunAsync(
        NetworkDiagnosticRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<string> errors = ValidateRequest(request);
        string host = (request.HostName ?? "").Trim();
        if (errors.Count > 0)
        {
            string combined = string.Join(" ", errors);
            return new NetworkDiagnosticReport(
                HostName: host,
                ExecutedAtUtc: _utcNowProvider().ToUniversalTime(),
                DnsProbe: new DnsResolutionProbeResult(host, false, [], 0, combined),
                TcpProbe: null,
                PingProbe: null,
                Diagnostics: errors.Select(e => new NetworkInventoryDiagnostic("InvalidDiagnosticRequest", e)).ToArray());
        }

        var normalized = request with { HostName = host };
        try
        {
            return await _provider.RunDiagnosticsAsync(normalized, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new NetworkDiagnosticReport(
                HostName: host,
                ExecutedAtUtc: _utcNowProvider().ToUniversalTime(),
                DnsProbe: new DnsResolutionProbeResult(host, false, [], 0, ex.Message),
                TcpProbe: null,
                PingProbe: null,
                Diagnostics: [new NetworkInventoryDiagnostic("DiagnosticsProviderError", ex.Message, ErrorCode: ex.HResult)]);
        }
    }
}
