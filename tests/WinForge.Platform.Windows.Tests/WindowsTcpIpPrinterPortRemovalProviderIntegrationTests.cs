using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsTcpIpPrinterPortRemovalProviderIntegrationTests
{
    private static readonly WindowsTcpIpPrinterPortRemovalProvider.InstalledMonitorInfo[] StandardTestMonitors =
    [
        new("Standard TCP/IP Port", "Windows x64", "tcpmon.dll"),
        new("Local Port", "Windows x64", "localspl.dll"),
        new("WSD Port", "Windows x64", "wsdmon.dll"),
        new("USB Monitor", "Windows x64", "usbmon.dll"),
        new("HP Standard TCP/IP Port", "Windows x64", "HPtcpMon.dll"), // Vendor monitor with "Standard TCP/IP" in name
        new("Vendor TCP Port", "Windows x64", "vendor.dll")
    ];

    [Theory]
    // 1. Exact Standard TCP/IP monitor mapping to tcpmon.dll -> accepted
    [InlineData("Standard TCP/IP Port", true)]
    [InlineData("standard tcp/ip port", true)]
    [InlineData("STANDARD TCP/IP PORT", true)]
    // 2. Real Windows EnumPorts DLL identity form -> accepted (fallback to tcpmon.dll when DLL is installed)
    [InlineData("TCPMON.DLL", true)]
    [InlineData("tcpmon.dll", true)]
    [InlineData("TcpMon.dll", true)]
    // 3. Vendor monitor with "Standard TCP/IP" in name whose DLL is HPtcpMon.dll -> rejected
    [InlineData("HP Standard TCP/IP Port", false)]
    // 4. Vendor monitor whose DLL is vendor.dll -> rejected
    [InlineData("Vendor TCP Port", false)]
    // 5. Arbitrary vendor DLL names (even if installed) -> rejected
    [InlineData("HPtcpMon.dll", false)]
    [InlineData("localspl.dll", false)]
    [InlineData("wsdmon.dll", false)]
    [InlineData("usbmon.dll", false)]
    [InlineData("vendor.dll", false)]
    // 6. Local / WSD / USB port monitors -> rejected
    [InlineData("Local Port", false)]
    [InlineData("WSD Port", false)]
    [InlineData("USB Monitor", false)]
    // 7. Arbitrary text or DLL name where no matching monitor record exists -> rejected
    [InlineData("NonExistentMonitor", false)]
    [InlineData("nonexistent.dll", false)]
    // 8. Null, empty, or whitespace -> rejected
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void IsStandardTcpIpPort_ClassifiesAuthoritativelyViaMonitorDll(string? portMonitorName, bool expected)
    {
        bool result = WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort(portMonitorName, StandardTestMonitors);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void IsStandardTcpIpPort_WhenMonitorsCollectionNullOrEmpty_ReturnsFalse()
    {
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("Standard TCP/IP Port", null));
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("Standard TCP/IP Port", []));
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", null));
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", []));
    }

    [Fact]
    public void IsStandardTcpIpPort_WhenDllIdentityPassedButNoTcpmonDllInstalled_ReturnsFalse()
    {
        WindowsTcpIpPrinterPortRemovalProvider.InstalledMonitorInfo[] monitorsWithoutTcpmon =
        [
            new("Local Port", "Windows x64", "localspl.dll"),
            new("HP Standard TCP/IP Port", "Windows x64", "HPtcpMon.dll"),
            new("WSD Port", "Windows x64", "wsdmon.dll")
        ];

        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", monitorsWithoutTcpmon));
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("tcpmon.dll", monitorsWithoutTcpmon));
    }

    [Fact]
    public void IsStandardTcpIpPort_WhenExactNameMatchExistsWithNonTcpmonDll_PrecludesDllFallbackAndReturnsFalse()
    {
        // Name-match precedence / fail-closed behavior:
        // If an installed monitor has Name = "tcpmon.dll" and DLLName = "vendor.dll",
        // and another monitor has Name = "Standard TCP/IP Port" and DLLName = "tcpmon.dll",
        // input "tcpmon.dll" must match the pName "tcpmon.dll" and fail because its DLL is "vendor.dll".
        WindowsTcpIpPrinterPortRemovalProvider.InstalledMonitorInfo[] spoofedMonitors =
        [
            new("tcpmon.dll", "Windows x64", "vendor.dll"),
            new("Standard TCP/IP Port", "Windows x64", "tcpmon.dll")
        ];

        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("tcpmon.dll", spoofedMonitors));
        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", spoofedMonitors));
    }

    [Fact]
    public void IsStandardTcpIpPort_WhenMultipleDistinctMonitorNamesClaimTcpmonDll_FailsClosed()
    {
        // Ambiguous DLL ownership fail-closed:
        WindowsTcpIpPrinterPortRemovalProvider.InstalledMonitorInfo[] ambiguousMonitors =
        [
            new("Standard TCP/IP Port", "Windows x64", "tcpmon.dll"),
            new("ThirdParty TCP/IP Port", "Windows x64", "tcpmon.dll")
        ];

        Assert.False(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", ambiguousMonitors));
    }

    [Fact]
    public void IsStandardTcpIpPort_WhenLocalizedMonitorInstalled_MatchesViaPNameAndDllFallback()
    {
        WindowsTcpIpPrinterPortRemovalProvider.InstalledMonitorInfo[] localizedMonitors =
        [
            new("Standard TCP/IP-Port", "Windows x64", "tcpmon.dll"),
            new("Local Port", "Windows x64", "localspl.dll")
        ];

        // Exact localized pName match
        Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("Standard TCP/IP-Port", localizedMonitors));
        Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("standard tcp/ip-port", localizedMonitors));

        // Real Windows DLL-identity fallback
        Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("TCPMON.DLL", localizedMonitors));
        Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort("tcpmon.dll", localizedMonitors));
    }

    [Theory]
    [InlineData("IP_192.168.1.100", "IP_192.168.1.100", true)]
    [InlineData("ip_192.168.1.100", "IP_192.168.1.100", true)]
    [InlineData("IP_192.168.1.100", "ip_192.168.1.100", true)]
    [InlineData("IP_192.168.1.10,IP_192.168.1.100,IP_192.168.1.200", "IP_192.168.1.100", true)]
    [InlineData("IP_192.168.1.10, IP_192.168.1.100 , IP_192.168.1.200", "IP_192.168.1.100", true)]
    [InlineData("IP_192.168.1.100,IP_192.168.1.10", "IP_192.168.1.100", true)]
    [InlineData("IP_192.168.1.10,IP_192.168.1.100", "IP_192.168.1.100", true)]
    [InlineData("IP_192.168.2.40,IP_192.168.2.50", "IP_192.168.2.50", true)]
    [InlineData("IP_192.168.2.40, IP_192.168.2.50", "IP_192.168.2.50", true)]
    [InlineData("IP_192.168.2.40,, ,IP_192.168.2.50", "IP_192.168.2.50", true)]
    [InlineData("IP_192.168.2.5", "IP_192.168.2.50", false)]
    [InlineData("IP_192.168.2.50", "IP_192.168.2.5", false)]
    [InlineData("IP_192.168.1.10", "IP_192.168.1.100", false)]
    [InlineData("IP_192.168.1.1000", "IP_192.168.1.100", false)]
    [InlineData("IP_192.168.1.1", "IP_192.168.1.100", false)]
    [InlineData("COM1:,LPT1:", "IP_192.168.1.100", false)]
    [InlineData(null, "IP_192.168.1.100", false)]
    [InlineData("", "IP_192.168.1.100", false)]
    [InlineData("   ", "IP_192.168.1.100", false)]
    [InlineData("IP_192.168.1.100", null, false)]
    [InlineData("IP_192.168.1.100", "", false)]
    [InlineData("IP_192.168.1.100", "   ", false)]
    public void IsPortUsedByQueue_EvaluatesCorrectly(string? queuePorts, string? targetPort, bool expected)
    {
        bool result = WindowsTcpIpPrinterPortRemovalProvider.IsPortUsedByQueue(queuePorts, targetPort!);

        Assert.Equal(expected, result);
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortRemovalAsync_WhenPortDoesNotExist_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortRemovalProvider();
        var request = new TcpIpPrinterPortRemovalRequest
        {
            PortName = $"NonExistentPort_{Guid.NewGuid():N}"
        };

        var plan = await provider.PlanTcpIpPrinterPortRemovalAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.PortExists);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("not found"));
    }

    [WindowsIntegrationFact]
    public async Task PlanTcpIpPrinterPortRemovalAsync_WhenPortNotStandardTcpIp_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsTcpIpPrinterPortRemovalProvider();
        var request = new TcpIpPrinterPortRemovalRequest
        {
            PortName = "PORTPROMPT:"
        };

        var plan = await provider.PlanTcpIpPrinterPortRemovalAsync(request);

        Assert.NotNull(plan);
        Assert.True(plan.PortExists);
        Assert.False(plan.IsStandardTcpIpPort);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("only remove ports owned by the Windows Standard TCP/IP Port Monitor"));
    }

    [WindowsIntegrationFact]
    public async Task GetStandardTcpIpPortsAsync_WhenOptedIn_EnumeratesOnlyStandardPorts()
    {
        var provider = new WindowsTcpIpPrinterPortRemovalProvider();
        var installedMonitors = WindowsTcpIpPrinterPortRemovalProvider.EnumerateInstalledMonitorsCore();

        var ports = await provider.GetStandardTcpIpPortsAsync();

        Assert.NotNull(ports);
        Assert.All(ports, p => Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort(p.MonitorName, installedMonitors)));
    }

    [WindowsIntegrationFact]
    public async Task ApplyTcpIpPrinterPortRemovalAsync_WhenOptedIn_RemovesPortAndVerifiesAbsentWithCleanup()
    {
        string uniquePortName = $"WF_Test_Rem_{Guid.NewGuid():N}"[..28];
        string testIp = "192.0.2.140";
        int testTcpPort = 9100;

        // Ensure absent before test
        Assert.False(WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(uniquePortName));

        // Capture default printer before test
        string? initialDefault = WindowsDefaultPrinterRemediationProvider.GetDefaultPrinterInternal();

        // Create disposable test port
        var (createSuccess, createError, openError, _) = WindowsTcpIpPrinterPortCreationProvider.CreatePortCore(uniquePortName, testIp, testTcpPort);
        if (!createSuccess)
        {
            // In non-elevated test environments, OpenPrinter on XcvMonitor or XcvData AddPort fails with Access Denied (Win32 error 5)
            Assert.True(openError == 5 || (createError != null && (createError.Contains("5") || createError.Contains("Access", StringComparison.OrdinalIgnoreCase))), createError);
            return;
        }

        try
        {
            // Verify port exists and is ready
            Assert.True(WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(uniquePortName));

            // Verify live Windows identity resolution:
            // PORT_INFO_2.pMonitorName -> matching MONITOR_INFO_2.pName -> MONITOR_INFO_2.pDLLName == "tcpmon.dll"
            var allPorts = WindowsTcpIpPrinterPortCreationProvider.EnumerateExistingPortsCore();
            var portInfo = allPorts.First(p => string.Equals(p.Name, uniquePortName, StringComparison.OrdinalIgnoreCase));
            var installedMonitors = WindowsTcpIpPrinterPortRemovalProvider.EnumerateInstalledMonitorsCore();
            Assert.True(WindowsTcpIpPrinterPortRemovalProvider.IsStandardTcpIpPort(portInfo.MonitorName, installedMonitors));

            var removalProvider = new WindowsTcpIpPrinterPortRemovalProvider();
            var plan = await removalProvider.PlanTcpIpPrinterPortRemovalAsync(new TcpIpPrinterPortRemovalRequest
            {
                PortName = uniquePortName
            });

            Assert.NotNull(plan);
            Assert.True(plan.PortExists);
            Assert.True(plan.IsStandardTcpIpPort);
            Assert.False(plan.IsInUse);
            Assert.True(plan.CanApply);
            Assert.Single(plan.PlannedChanges, c => c.Action == RemediationAction.Update);

            // Execute removal via product provider
            var result = await removalProvider.ApplyTcpIpPrinterPortRemovalAsync(plan);

            Assert.NotNull(result);
            Assert.True(result.Success);
            Assert.True(result.DeleteReportedSuccess);
            Assert.True(result.DeleteVerified);
            Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
            Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
            Assert.False(result.CanRollback);

            // Verify absent in Windows
            Assert.False(WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(uniquePortName));

            // Verify default printer remains unchanged
            string? finalDefault = WindowsDefaultPrinterRemediationProvider.GetDefaultPrinterInternal();
            Assert.Equal(initialDefault, finalDefault);
        }
        finally
        {
            // Defensive teardown cleanup in case test failed midway
            if (WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(uniquePortName))
            {
                WindowsTcpIpPrinterPortCreationProvider.DeletePortInternal(uniquePortName, out _);
            }
        }
    }
}
