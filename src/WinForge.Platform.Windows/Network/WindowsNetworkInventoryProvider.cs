using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using Microsoft.Win32;
using WinForge.Core.Network;

namespace WinForge.Platform.Windows.Network;

public sealed class WindowsNetworkInventoryProvider : INetworkInventoryProvider
{
    public Task<NetworkInventoryResult> CollectAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() => CollectCore(cancellationToken), cancellationToken);
    }

    private static NetworkInventoryResult CollectCore(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        NetworkInterface[] interfaces = NetworkInterface.GetAllNetworkInterfaces();
        var adapters = new List<NetworkAdapterInfo>(interfaces.Length);
        var diagnostics = new List<NetworkInventoryDiagnostic>();
        bool isPartial = false;

        foreach (NetworkInterface ni in interfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                IPInterfaceProperties props = ni.GetIPProperties();
                string[] ipv4 = props.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(u => u.Address.ToString())
                    .ToArray();
                string[] ipv6 = props.UnicastAddresses
                    .Where(u => u.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    .Select(u => u.Address.ToString())
                    .ToArray();
                string[] gateways = props.GatewayAddresses
                    .Select(g => g.Address.ToString())
                    .ToArray();
                string[] dns = props.DnsAddresses
                    .Select(d => d.ToString())
                    .ToArray();

                bool? isDhcpDns = TryReadIsDhcpDns(ni.Id);
                string mac = FormatMac(ni.GetPhysicalAddress());

                adapters.Add(new NetworkAdapterInfo(
                    Id: ni.Id,
                    Name: ni.Name,
                    Description: ni.Description,
                    InterfaceType: ni.NetworkInterfaceType.ToString(),
                    OperationalStatus: ni.OperationalStatus.ToString(),
                    IsUp: ni.OperationalStatus == OperationalStatus.Up,
                    SpeedBitsPerSecond: ni.Speed,
                    MacAddress: mac,
                    IsDhcpDnsEnabled: isDhcpDns,
                    IPv4Addresses: ipv4,
                    IPv6Addresses: ipv6,
                    GatewayAddresses: gateways,
                    DnsServerAddresses: dns));
            }
            catch (Exception ex) when (ex is NetworkInformationException or PlatformNotSupportedException or UnauthorizedAccessException or SecurityException)
            {
                isPartial = true;
                diagnostics.Add(new NetworkInventoryDiagnostic(
                    Code: "AdapterInspectionFailed",
                    Message: $"Could not read full properties for adapter '{ni.Name}': {ex.Message}",
                    AdapterId: ni.Id,
                    ErrorCode: ex.HResult));
            }
        }

        return new NetworkInventoryResult(adapters, isPartial, diagnostics, DateTimeOffset.UtcNow);
    }

    internal sealed record RegistryDnsSnapshot(
        bool IsDhcpDns,
        IReadOnlyList<string> ConfiguredServers);

    internal static bool? TryReadIsDhcpDns(string adapterId)
        => TryReadRegistryDnsSnapshot(adapterId)?.IsDhcpDns;

    internal static RegistryDnsSnapshot? TryReadRegistryDnsSnapshot(string adapterId)
    {
        if (!Guid.TryParse(adapterId, out Guid parsed))
            return null;

        string subKey = $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{parsed:B}";
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(subKey, writable: false);
            if (key is null)
                return null;

            string? nameServer = key.GetValue("NameServer") as string;
            string? profileNameServer = key.GetValue("ProfileNameServer") as string;
            int? enableDhcp = key.GetValue("EnableDHCP") switch
            {
                int i => i,
                uint u when u <= int.MaxValue => (int)u,
                _ => null
            };

            return ParseRegistryDnsSnapshot(nameServer, profileNameServer, enableDhcp);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    internal static RegistryDnsSnapshot? ParseRegistryDnsSnapshot(
        string? nameServer,
        string? profileNameServer,
        int? enableDhcp)
    {
        IReadOnlyList<string> configured = ParseDnsServerList(nameServer);
        if (configured.Count == 0)
            configured = ParseDnsServerList(profileNameServer);

        if (configured.Count > 0)
            return new RegistryDnsSnapshot(IsDhcpDns: false, ConfiguredServers: configured);

        if (enableDhcp != 1)
            return null;

        return new RegistryDnsSnapshot(IsDhcpDns: true, ConfiguredServers: []);
    }

    private static IReadOnlyList<string> ParseDnsServerList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        string[] tokens = raw.Split([',', ' ', '\t', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var servers = new List<string>(tokens.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string token in tokens)
        {
            if (IPAddress.TryParse(token, out IPAddress? ip) && ip.AddressFamily == AddressFamily.InterNetwork)
            {
                string canonical = ip.ToString();
                if (seen.Add(canonical))
                    servers.Add(canonical);
            }
        }

        return servers;
    }

    private static string FormatMac(PhysicalAddress? address)
    {
        if (address is null)
            return "";
        byte[] bytes = address.GetAddressBytes();
        if (bytes.Length == 0)
            return "";
        return string.Join("-", bytes.Select(b => b.ToString("X2")));
    }
}
