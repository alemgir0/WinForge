using WinForge.Core.Printing;
using WinForge.Core.Remediation;
using Xunit;

namespace WinForge.Core.Tests;

public sealed class PrinterQueueCreationModelsTests
{
    [Fact]
    public void PrinterQueueDataTypeResolution_EnumValues_AreExpected()
    {
        Assert.Equal(0, (int)PrinterQueueDataTypeResolution.Explicit);
        Assert.Equal(1, (int)PrinterQueueDataTypeResolution.WindowsDefault);
    }

    [Fact]
    public void PrinterQueueCreationPlan_DefaultValues_AreExpected()
    {
        var plan = new PrinterQueueCreationPlan
        {
            QueueName = "TestQueue",
            DriverName = "TestDriver",
            PortName = "TestPort"
        };

        Assert.Equal("TestQueue", plan.QueueName);
        Assert.Equal("TestDriver", plan.DriverName);
        Assert.Equal("TestPort", plan.PortName);
        Assert.Equal(string.Empty, plan.PrintProcessor);
        Assert.Equal(string.Empty, plan.DataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, plan.DataTypeResolution);
        Assert.False(plan.DriverExists);
        Assert.False(plan.PortExists);
        Assert.False(plan.QueueAlreadyExists);
        Assert.False(plan.PrintConfigurationResolved);
        Assert.False(plan.CanApply);
        Assert.Empty(plan.PlannedChanges);
        Assert.Equal(string.Empty, plan.Assessment);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void PrinterQueueCreationReceipt_Properties_SetAndGetCorrectly()
    {
        var timestamp = DateTimeOffset.UtcNow;
        var receipt = new PrinterQueueCreationReceipt
        {
            QueueName = "OfficeQueue",
            DriverName = "Canon Driver",
            PortName = "192.168.1.10",
            PrintProcessor = "winprint",
            DataType = "RAW",
            Timestamp = timestamp
        };

        Assert.Equal("OfficeQueue", receipt.QueueName);
        Assert.Equal("Canon Driver", receipt.DriverName);
        Assert.Equal("192.168.1.10", receipt.PortName);
        Assert.Equal("winprint", receipt.PrintProcessor);
        Assert.Equal("RAW", receipt.DataType);
        Assert.Equal(timestamp, receipt.Timestamp);
    }

    [Fact]
    public void PrinterQueueCreationApplyResult_Properties_SetAndGetCorrectly()
    {
        var receipt = new PrinterQueueCreationReceipt
        {
            QueueName = "OfficeQueue",
            DriverName = "Canon Driver",
            PortName = "192.168.1.10",
            PrintProcessor = "winprint",
            DataType = "RAW"
        };

        var result = new PrinterQueueCreationApplyResult
        {
            Success = true,
            QueueName = "OfficeQueue",
            Receipt = receipt,
            VerificationStatus = RemediationVerificationStatus.Succeeded,
            VerificationDetails = [],
            Message = "Queue created successfully"
        };

        Assert.True(result.Success);
        Assert.Equal("OfficeQueue", result.QueueName);
        Assert.NotNull(result.Receipt);
        Assert.Equal(RemediationVerificationStatus.Succeeded, result.VerificationStatus);
        Assert.Equal(RemediationRollbackStatus.Unavailable, result.RollbackStatus);
        Assert.False(result.CanRollback);
        Assert.Empty(result.VerificationDetails);
        Assert.Equal("Queue created successfully", result.Message);
    }
}
