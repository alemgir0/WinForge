using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsNetworkPrinterCreationProviderIntegrationTests
{
    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenInvalidIPv4_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "WinForge_TestQueue",
            DriverName = "Microsoft Print to PDF",
            PortName = "IP_Invalid",
            IPv4Address = "not-an-ip-address",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("not a valid IPv4 address literal"));
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenHostnameProvided_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "WinForge_TestQueue",
            DriverName = "Microsoft Print to PDF",
            PortName = "IP_printer.corp.local",
            IPv4Address = "printer.corp.local",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("not a valid IPv4 address literal"));
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenIPv6Provided_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "WinForge_TestQueue",
            DriverName = "Microsoft Print to PDF",
            PortName = "IP_fe80",
            IPv4Address = "fe80::1",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("IPv6 address"));
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenTcpPortInvalid_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "WinForge_TestQueue",
            DriverName = "Microsoft Print to PDF",
            PortName = "IP_192.168.1.50",
            IPv4Address = "192.168.1.50",
            TcpPort = 0
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.Contains(plan.Warnings, w => w.Contains("invalid"));
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenPortAlreadyExists_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = $"WinForge_Test_{Guid.NewGuid():N}",
            DriverName = "Microsoft Print to PDF",
            PortName = "PORTPROMPT:",
            IPv4Address = "192.168.1.100",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.True(plan.PortAlreadyExists);
        Assert.Contains(plan.Warnings, w => w.Contains("already exists"));
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenDriverMissing_ReturnsNonApplicablePlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = $"WinForge_Test_{Guid.NewGuid():N}",
            DriverName = "NonExistentDriver_12345",
            PortName = $"IP_192.168.1_{Guid.NewGuid():N}",
            IPv4Address = "192.168.1.100",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.False(plan.CanApply);
        Assert.False(plan.DriverExists);
        Assert.Contains(plan.Warnings, w => w.Contains("not installed"));
    }

    [WindowsIntegrationFact]
    public async Task GetInstalledDriversAsync_WhenOptedIn_EnumeratesRealDriversSafely()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();
        var drivers = await provider.GetInstalledDriversAsync();

        Assert.NotNull(drivers);
        Assert.NotEmpty(drivers);
    }

    [WindowsIntegrationFact]
    public async Task IsStandardTcpIpMonitorAvailableAsync_WhenOptedIn_FindsStandardMonitor()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();
        bool available = await provider.IsStandardTcpIpMonitorAvailableAsync();

        Assert.True(available, "Standard TCP/IP Port monitor should be present on Windows.");
    }

    [WindowsIntegrationFact]
    public async Task PlanNetworkPrinterCreationAsync_WhenOptedInAndDriverHasTemplate_ProducesTwoUpdateActionsPlan()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();
        var drivers = await provider.GetInstalledDriversAsync();

        var driverWithTemplate = drivers.FirstOrDefault(d => d.Name.Contains("PDF", StringComparison.OrdinalIgnoreCase)) ?? drivers.First();

        string tempQueueName = $"WinForge_PlanTest_{Guid.NewGuid():N}";
        string tempPortName = $"IP_127.0.0.1_{Guid.NewGuid():N}";

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = tempQueueName,
            DriverName = driverWithTemplate.Name,
            PortName = tempPortName,
            IPv4Address = "127.0.0.1",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        Assert.Equal(tempQueueName, plan.QueueName);
        Assert.Equal(tempPortName, plan.PortName);
        Assert.Equal("127.0.0.1", plan.IPv4Address);
        Assert.Equal(9100, plan.TcpPort);
        Assert.Equal("RAW", plan.Protocol);
        Assert.False(plan.SnmpEnabled);
        Assert.True(plan.StandardTcpIpMonitorAvailable);

        if (plan.CanApply)
        {
            Assert.Equal(2, plan.PlannedChanges.Count);
            Assert.Contains(plan.PlannedChanges, c => c.Action == RemediationAction.Update && c.StepKind == NetworkPrinterCreationStepKind.CreateTcpIpPort);
            Assert.Contains(plan.PlannedChanges, c => c.Action == RemediationAction.Update && c.StepKind == NetworkPrinterCreationStepKind.CreatePrinterQueue);
        }
    }

    [WindowsIntegrationFact]
    public async Task ApplyNetworkPrinterCreationAsync_WhenOptedIn_CreatesAndVerifiesPortAndQueueWithGuaranteedCleanup()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var initialPrinters = await inventoryProvider.GetPrintersAsync();
        var initialDefault = initialPrinters.FirstOrDefault(p => p.IsDefault)?.Name;

        var drivers = await provider.GetInstalledDriversAsync();

        var pdfDriver = drivers.FirstOrDefault(d => d.Name.Contains("PDF", StringComparison.OrdinalIgnoreCase));
        if (pdfDriver == null)
        {
            // PDF driver not found on this test environment
            return;
        }

        string tempQueueName = $"WinForge_NetQueue_{Guid.NewGuid():N}";
        string tempPortName = $"IP_127.0.0.1_{Guid.NewGuid():N}";

        // Collision safety assertion
        Assert.False(WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(tempPortName));
        Assert.False(WindowsPrinterQueueCreationProvider.CheckPrinterExists(tempQueueName));

        var request = new NetworkPrinterCreationRequest
        {
            QueueName = tempQueueName,
            DriverName = pdfDriver.Name,
            PortName = tempPortName,
            IPv4Address = "127.0.0.1",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);
        if (!plan.CanApply)
        {
            return;
        }

        try
        {
            var applyResult = await provider.ApplyNetworkPrinterCreationAsync(plan);

            if (!applyResult.Success)
            {
                // In non-elevated environments, XcvData AddPort or AddPrinterW may fail with Access Denied (Win32 error 5)
                Assert.Contains("Access is denied", applyResult.Message);
                return;
            }

            Assert.True(applyResult.Success);
            Assert.Equal(RemediationVerificationStatus.Succeeded, applyResult.VerificationStatus);
            Assert.NotNull(applyResult.Receipt);
            Assert.True(applyResult.Receipt.PortCreated);
            Assert.True(applyResult.Receipt.PortVerified);
            Assert.True(applyResult.Receipt.QueueCreated);
            Assert.True(applyResult.Receipt.QueueVerified);
            Assert.Equal(RemediationRollbackStatus.Unavailable, applyResult.RollbackStatus);
            Assert.False(applyResult.CanRollback);
        }
        finally
        {
            // Guaranteed explicit opt-in test teardown in safe order:
            // 1. Queue first
            if (WindowsPrinterQueueCreationProvider.CheckPrinterExists(tempQueueName))
            {
                try
                {
                    var removalProvider = new WindowsPrinterRemovalProvider();
                    var cleanupPlan = await removalProvider.PlanPrinterRemovalAsync(tempQueueName);
                    if (cleanupPlan.CanApply)
                    {
                        var removalResult = await removalProvider.ApplyPrinterRemovalAsync(cleanupPlan);
                        Assert.True(removalResult.Success);
                    }
                }
                catch
                {
                    // Best-effort queue cleanup
                }
            }

            // 2. Port second
            if (WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(tempPortName))
            {
                WindowsTcpIpPrinterPortCreationProvider.DeletePortInternal(tempPortName, out _);
            }

            // 3. Verify clean deletion of both resources
            Assert.False(WindowsPrinterQueueCreationProvider.CheckPrinterExists(tempQueueName));
            Assert.False(WindowsTcpIpPrinterPortCreationProvider.CheckPortExists(tempPortName));

            // 4. Verify default printer was untouched
            var finalPrinters = await inventoryProvider.GetPrintersAsync();
            var finalDefault = finalPrinters.FirstOrDefault(p => p.IsDefault)?.Name;
            Assert.Equal(initialDefault, finalDefault);
        }
    }
}
