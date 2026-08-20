using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using Xunit;

namespace WinForge.Core.Tests;

public sealed class NetworkPrinterCreationModelsTests
{
    [Fact]
    public void NetworkPrinterCreationRequest_DefaultValues_AreExpected()
    {
        var request = new NetworkPrinterCreationRequest();

        Assert.Equal(string.Empty, request.QueueName);
        Assert.Equal(string.Empty, request.DriverName);
        Assert.Equal(string.Empty, request.PortName);
        Assert.Equal(string.Empty, request.IPv4Address);
        Assert.Equal(9100, request.TcpPort);
    }

    [Fact]
    public void NetworkPrinterCreationPlanItem_Properties_SetAndGetCorrectly()
    {
        var item = new NetworkPrinterCreationPlanItem
        {
            StepKind = NetworkPrinterCreationStepKind.CreateTcpIpPort,
            Layer = "Windows Standard TCP/IP Port Monitor",
            SettingName = "TCP/IP Printer Port",
            CurrentValue = "Absent",
            TargetValue = "IP_192.168.1.100",
            Action = RemediationAction.Update,
            Notes = "Create port"
        };

        Assert.Equal(NetworkPrinterCreationStepKind.CreateTcpIpPort, item.StepKind);
        Assert.Equal("Windows Standard TCP/IP Port Monitor", item.Layer);
        Assert.Equal(RemediationAction.Update, item.Action);
    }

    [Fact]
    public void NetworkPrinterCreationPlan_Properties_SetAndGetCorrectly()
    {
        var plannedItem = new NetworkPrinterCreationPlanItem
        {
            StepKind = NetworkPrinterCreationStepKind.CreatePrinterQueue,
            Layer = "Windows Printer Queue",
            SettingName = "Printer Queue",
            CurrentValue = "Absent",
            TargetValue = "TestQueue",
            Action = RemediationAction.Update,
            Notes = "Create queue"
        };

        var plan = new NetworkPrinterCreationPlan
        {
            QueueName = "TestQueue",
            DriverName = "Microsoft Print to PDF",
            PortName = "IP_192.168.1.100",
            IPv4Address = "192.168.1.100",
            TcpPort = 9100,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            DriverExists = true,
            PrintConfigurationResolved = true,
            QueueAlreadyExists = false,
            PortAlreadyExists = false,
            StandardTcpIpMonitorAvailable = true,
            CanApply = true,
            PlannedChanges = [plannedItem],
            Assessment = "Ready to create",
            Warnings = ["Warning 1"]
        };

        Assert.Equal("TestQueue", plan.QueueName);
        Assert.Equal("Microsoft Print to PDF", plan.DriverName);
        Assert.Equal("IP_192.168.1.100", plan.PortName);
        Assert.Equal("192.168.1.100", plan.IPv4Address);
        Assert.Equal(9100, plan.TcpPort);
        Assert.Equal("RAW", plan.Protocol);
        Assert.False(plan.SnmpEnabled);
        Assert.Equal("winprint", plan.PrintProcessor);
        Assert.Equal("RAW", plan.DataType);
        Assert.True(plan.DriverExists);
        Assert.True(plan.PrintConfigurationResolved);
        Assert.False(plan.QueueAlreadyExists);
        Assert.False(plan.PortAlreadyExists);
        Assert.True(plan.StandardTcpIpMonitorAvailable);
        Assert.True(plan.CanApply);
        Assert.Single(plan.PlannedChanges);
        Assert.Equal(NetworkPrinterCreationStepKind.CreatePrinterQueue, plan.PlannedChanges[0].StepKind);
        Assert.Equal("Ready to create", plan.Assessment);
        Assert.Single(plan.Warnings);
    }

    [Fact]
    public void NetworkPrinterCreationReceipt_Properties_SetAndGetCorrectly()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var receipt = new NetworkPrinterCreationReceipt
        {
            QueueName = "OfficePrinter",
            DriverName = "HP Universal Printing PCL 6",
            PortName = "IP_10.0.0.50",
            IPv4Address = "10.0.0.50",
            TcpPort = 9100,
            Protocol = "RAW",
            SnmpEnabled = false,
            PrintProcessor = "winprint",
            DataType = "RAW",
            PortCreated = true,
            PortVerified = true,
            QueueCreated = true,
            QueueVerified = true,
            Timestamp = timestamp
        };

        Assert.Equal("OfficePrinter", receipt.QueueName);
        Assert.Equal("HP Universal Printing PCL 6", receipt.DriverName);
        Assert.Equal("IP_10.0.0.50", receipt.PortName);
        Assert.Equal("10.0.0.50", receipt.IPv4Address);
        Assert.Equal(9100, receipt.TcpPort);
        Assert.Equal("RAW", receipt.Protocol);
        Assert.False(receipt.SnmpEnabled);
        Assert.Equal("winprint", receipt.PrintProcessor);
        Assert.Equal("RAW", receipt.DataType);
        Assert.True(receipt.PortCreated);
        Assert.True(receipt.PortVerified);
        Assert.True(receipt.QueueCreated);
        Assert.True(receipt.QueueVerified);
        Assert.Equal(timestamp, receipt.Timestamp);
    }

    [Fact]
    public void NetworkPrinterCreationApplyResult_Properties_SetAndGetCorrectly()
    {
        var receipt = new NetworkPrinterCreationReceipt
        {
            QueueName = "OfficePrinter",
            DriverName = "HP Universal Printing PCL 6",
            PortName = "IP_10.0.0.50",
            IPv4Address = "10.0.0.50",
            TcpPort = 9100,
            PortCreated = true,
            PortVerified = true,
            QueueCreated = true,
            QueueVerified = true
        };

        var portResult = new TcpIpPrinterPortCreationApplyResult
        {
            Success = true,
            PortName = "IP_10.0.0.50",
            VerificationStatus = RemediationVerificationStatus.Succeeded
        };

        var queueResult = new PrinterQueueCreationApplyResult
        {
            Success = true,
            QueueName = "OfficePrinter",
            VerificationStatus = RemediationVerificationStatus.Succeeded
        };

        var result = new NetworkPrinterCreationApplyResult
        {
            Success = true,
            QueueName = "OfficePrinter",
            PortName = "IP_10.0.0.50",
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            PortStepResult = portResult,
            QueueStepResult = queueResult,
            VerificationDetails = [],
            Message = "Successfully created"
        };

        Assert.True(result.Success);
        Assert.Equal("OfficePrinter", result.QueueName);
        Assert.Equal("IP_10.0.0.50", result.PortName);
        Assert.NotNull(result.Receipt);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.NotNull(result.PortStepResult);
        Assert.NotNull(result.QueueStepResult);
        Assert.Empty(result.VerificationDetails);
        Assert.Equal("Successfully created", result.Message);
    }
}
