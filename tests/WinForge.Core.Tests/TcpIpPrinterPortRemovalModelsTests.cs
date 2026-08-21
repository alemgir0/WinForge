using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using Xunit;

namespace WinForge.Core.Tests;

public sealed class TcpIpPrinterPortRemovalModelsTests
{
    [Fact]
    public void TcpIpPrinterPortRemovalRequest_DefaultProperties_AreEmpty()
    {
        var request = new TcpIpPrinterPortRemovalRequest();

        Assert.Equal(string.Empty, request.PortName);
    }

    [Fact]
    public void TcpIpPrinterPortRemovalSnapshot_DefaultProperties_AreInitialized()
    {
        var snapshot = new TcpIpPrinterPortRemovalSnapshot();

        Assert.Equal(string.Empty, snapshot.PortName);
        Assert.Equal(string.Empty, snapshot.MonitorName);
        Assert.Equal(string.Empty, snapshot.HostAddress);
        Assert.Equal(string.Empty, snapshot.IPAddress);
        Assert.Equal(0u, snapshot.Protocol);
        Assert.Equal(0u, snapshot.PortNumber);
        Assert.Equal(0u, snapshot.SNMPEnabled);
        Assert.False(snapshot.ConfigReadSuccessfully);
        Assert.Empty(snapshot.UsingQueuesAtAnalyze);
        Assert.True(snapshot.Timestamp <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public void TcpIpPrinterPortRemovalPlan_DefaultProperties_AreInitialized()
    {
        var plan = new TcpIpPrinterPortRemovalPlan();

        Assert.Equal(string.Empty, plan.PortName);
        Assert.False(plan.PortExists);
        Assert.False(plan.IsStandardTcpIpPort);
        Assert.Equal(string.Empty, plan.MonitorName);
        Assert.False(plan.IsInUse);
        Assert.Empty(plan.UsingQueues);
        Assert.Null(plan.EffectiveConfiguration);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.PlannedChanges);
        Assert.Equal(string.Empty, plan.Assessment);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void TcpIpPrinterPortRemovalApplyResult_RollbackStatusAndCanRollback_AreAlwaysUnavailableAndFalse()
    {
        var result = new TcpIpPrinterPortRemovalApplyResult
        {
            Success = true,
            PortName = "IP_192.168.1.100",
            DeleteReportedSuccess = true,
            DeleteVerified = true,
            VerificationStatus = RemediationVerificationStatus.Succeeded
        };

        Assert.True(result.Success);
        Assert.Equal("IP_192.168.1.100", result.PortName);
        Assert.True(result.DeleteReportedSuccess);
        Assert.True(result.DeleteVerified);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Empty(result.VerificationDetails);
        Assert.Equal(string.Empty, result.Message);
    }

    [Fact]
    public void TcpIpPrinterPortRemovalApplyResult_FailureState_MaintainsCorrectProperties()
    {
        var snapshot = new TcpIpPrinterPortRemovalSnapshot
        {
            PortName = "IP_192.168.1.100",
            MonitorName = "Standard TCP/IP Port",
            HostAddress = "192.168.1.100",
            IPAddress = "192.168.1.100",
            Protocol = 1,
            PortNumber = 9100,
            SNMPEnabled = 0,
            ConfigReadSuccessfully = true
        };

        var result = new TcpIpPrinterPortRemovalApplyResult
        {
            Success = false,
            PortName = "IP_192.168.1.100",
            DeleteReportedSuccess = false,
            DeleteVerified = false,
            Snapshot = snapshot,
            VerificationStatus = RemediationVerificationStatus.Failed,
            Message = "Access is denied."
        };

        Assert.False(result.Success);
        Assert.Equal("IP_192.168.1.100", result.PortName);
        Assert.False(result.DeleteReportedSuccess);
        Assert.False(result.DeleteVerified);
        Assert.NotNull(result.Snapshot);
        Assert.Equal("Standard TCP/IP Port", result.Snapshot.MonitorName);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
        Assert.Equal(RemediationVerificationStatus.Failed, result.VerificationStatus);
        Assert.Equal("Access is denied.", result.Message);
    }
}
