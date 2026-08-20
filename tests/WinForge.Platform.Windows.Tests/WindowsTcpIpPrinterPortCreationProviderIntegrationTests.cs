using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsTcpIpPrinterPortCreationProviderIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenInvalidIPv4_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_Invalid",
            IPv4Address = "not-an-ip-address",
            TcpPort = 9100
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("not a valid IPv4 address literal"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenHostnameProvided_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_printer.local",
            IPv4Address = "printer.corp.local",
            TcpPort = 9100
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("not a valid IPv4 address literal"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenIPv6Provided_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_fe80",
            IPv4Address = "fe80::1",
            TcpPort = 9100
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("IPv6 address"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenTcpPortZero_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 0
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("invalid"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenTcpPortNegative_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = -1
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("invalid"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenTcpPortExceeds65535_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 65536
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("invalid"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenTcpPort100000_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 100000
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("invalid"));
    }

    [WindowsIntegrationFact]
    public async Task IsStandardTcpIpMonitorAvailableAsync_WhenOptedIn_FindsStandardMonitor()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        bool available = await provider.IsStandardTcpIpMonitorAvailableAsync();

        Assert.True(available, "Standard TCP/IP Port monitor should be present on Windows.");
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortCreationAsync_WhenOptedIn_ValidatesExistingPorts()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = "PORTPROMPT:",
            IPv4Address = "192.168.1.100",
            TcpPort = 9100
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.True(plan.PortAlreadyExists);
        Assert.Contains(plan.Warnings, w => w.Contains("already exists"));
    }

    [WindowsIntegrationFact]
    public async Task ApplyTcpIpPrinterPortCreationAsync_WhenOptedIn_CreatesAndVerifiesPortAndPerformsCleanup()
    {
        var provider = new WindowsTcpIpPrinterPortCreationProvider();
        string tempPortName = $"WinForge_TestPort_{Guid.NewGuid():N}";

        var request = new TcpIpPrinterPortCreationRequest
        {
            PortName = tempPortName,
            IPv4Address = "127.0.0.1",
            TcpPort = 9100
        };

        var plan = await provider.PlanTcpIpPrinterPortCreationAsync(request);
        Assert.True(plan.CanApply, $"Plan for '{tempPortName}' should be applicable.");
        Assert.Equal("RAW", plan.Protocol);
        Assert.False(plan.SnmpEnabled);

        try
        {
            var applyResult = await provider.ApplyTcpIpPrinterPortCreationAsync(plan);

            if (!applyResult.Success)
            {
                // In non-elevated environments, OpenPrinter on XcvMonitor or XcvData AddPort may fail with Access Denied (Win32 error 5)
                Assert.Contains("Access is denied", applyResult.Message);
                return;
            }

            Assert.True(applyResult.Success);
            Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);
            Assert.False(applyResult.CanRollback);
            Assert.NotNull(applyResult.Receipt);
            Assert.Equal(tempPortName, applyResult.Receipt.PortName);
            Assert.Equal("127.0.0.1", applyResult.Receipt.IPv4Address);
            Assert.Equal(9100, applyResult.Receipt.TcpPort);
            Assert.Equal("RAW", applyResult.Receipt.Protocol);
            Assert.False(applyResult.Receipt.SnmpEnabled);
        }
        finally
        {
            // Guaranteed explicit opt-in test teardown
            WindowsTcpIpPrinterPortCreationProvider.DeletePortInternal(tempPortName, out _);
        }
    }
}
