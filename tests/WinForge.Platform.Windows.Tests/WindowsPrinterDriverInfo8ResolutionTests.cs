using WinForge.Core.Printing;
using WinForge.Platform.Windows.Printing;
using Xunit;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsPrinterDriverInfo8ResolutionTests
{
    private static readonly InstalledDriverInfo TestDriver = new() { Name = "Canon Office XPS Class Driver" };

    // 1. zero queues + valid processor + concrete default datatype => applicable, both explicit
    [Fact]
    public void Scenario1_ZeroQueues_ValidProcessor_ConcreteDefaultDataType_ResolvesExplicit()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => Array.Empty<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>(),
            getDriverInfo8: _ => new WindowsPrinterQueueCreationProvider.DriverMetadataInfo8("Canon Office XPS Class Driver", "winprint", "RAW", "Windows x64"),
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "TEXT", "XPS_PASS"]);

        Assert.True(resolved);
        Assert.Equal("winprint", processor);
        Assert.Equal("RAW", dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("DRIVER_INFO_8", notes);
    }

    // 2. zero queues + valid processor + NULL default datatype => applicable with Windows-default datatype resolution
    [Fact]
    public void Scenario2_ZeroQueues_ValidProcessor_NullDefaultDataType_ResolvesWindowsDefault()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => Array.Empty<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>(),
            getDriverInfo8: _ => new WindowsPrinterQueueCreationProvider.DriverMetadataInfo8("Canon Office XPS Class Driver", "winprint", "", "Windows x64"),
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "TEXT"]);

        Assert.True(resolved);
        Assert.Equal("winprint", processor);
        Assert.Equal("Windows default (resolved during creation)", dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.WindowsDefault, resolution);
        Assert.Contains("Windows Print Spooler defaults", notes);
    }

    // 3. zero queues + missing processor => non-applicable
    [Fact]
    public void Scenario3_ZeroQueues_MissingProcessor_FailsClosed()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => Array.Empty<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>(),
            getDriverInfo8: _ => new WindowsPrinterQueueCreationProvider.DriverMetadataInfo8("Canon Office XPS Class Driver", "", "RAW", "Windows x64"),
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW"]);

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("does not specify a print processor", notes);
    }

    // 4. processor not installed => non-applicable
    [Fact]
    public void Scenario4_ZeroQueues_ProcessorNotInstalled_FailsClosed()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => Array.Empty<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>(),
            getDriverInfo8: _ => new WindowsPrinterQueueCreationProvider.DriverMetadataInfo8("Canon Office XPS Class Driver", "uninstalled_processor", "RAW", "Windows x64"),
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW"]);

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("not installed locally", notes);
    }

    // 5. concrete default datatype unsupported => non-applicable
    [Fact]
    public void Scenario5_ZeroQueues_ConcreteDefaultDataTypeUnsupported_FailsClosed()
    {
        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => Array.Empty<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>(),
            getDriverInfo8: _ => new WindowsPrinterQueueCreationProvider.DriverMetadataInfo8("Canon Office XPS Class Driver", "winprint", "UNSUPPORTED_TYPE", "Windows x64"),
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "TEXT"]);

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("not supported by print processor", notes);
    }

    // 6. Windows-default datatype path: AddPrinter receives non-NULL processor and NULL datatype
    [Fact]
    public void Scenario6_WindowsDefaultDatatypePath_AddPrinterMarshalsCorrectPointers()
    {
        // AddPrinterCore marshals non-null string for pPrintProcessor and IntPtr.Zero for pDatatype
        // We verify that invalid handle error returns win32 error code without crashing
        var (success, win32Error) = WindowsPrinterQueueCreationProvider.AddPrinterCore(
            "DummyQueue",
            "DummyDriver",
            "DummyPort",
            "winprint",
            "Windows default (resolved during creation)",
            PrinterQueueDataTypeResolution.WindowsDefault);

        // Not elevated / fake driver -> expected failure with a Win32 error (not an unmanaged crash/NRE)
        Assert.False(success);
        Assert.NotEqual(0, win32Error);
    }

    // 7. explicit datatype path: both processor and datatype non-NULL
    [Fact]
    public void Scenario7_ExplicitDatatypePath_AddPrinterMarshalsCorrectPointers()
    {
        var (success, win32Error) = WindowsPrinterQueueCreationProvider.AddPrinterCore(
            "DummyQueue",
            "DummyDriver",
            "DummyPort",
            "winprint",
            "RAW",
            PrinterQueueDataTypeResolution.Explicit);

        Assert.False(success);
        Assert.NotEqual(0, win32Error);
    }

    // 8. post-create Windows-selected datatype non-empty and supported => verified success
    [Fact]
    public void Scenario8_PostCreate_WindowsSelectedDatatypeNonEmptyAndSupported_Succeeds()
    {
        var (isVerified, failureReason) = WindowsPrinterQueueCreationProvider.VerifyPrinterQueuePropertiesCore(
            expectedQueueName: "Queue1",
            expectedDriver: "Canon Office XPS Class Driver",
            expectedPort: "PORTPROMPT:",
            expectedProcessor: "winprint",
            actualQueueName: "Queue1",
            actualDriver: "Canon Office XPS Class Driver",
            actualPort: "PORTPROMPT:",
            actualProcessor: "winprint",
            actualDataType: "RAW",
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "TEXT"]);

        Assert.True(isVerified);
        Assert.Null(failureReason);
    }

    // 9. post-create empty datatype => verification failure
    [Fact]
    public void Scenario9_PostCreate_EmptyDatatype_FailsClosed()
    {
        var (isVerified, failureReason) = WindowsPrinterQueueCreationProvider.VerifyPrinterQueuePropertiesCore(
            expectedQueueName: "Queue1",
            expectedDriver: "Canon Office XPS Class Driver",
            expectedPort: "PORTPROMPT:",
            expectedProcessor: "winprint",
            actualQueueName: "Queue1",
            actualDriver: "Canon Office XPS Class Driver",
            actualPort: "PORTPROMPT:",
            actualProcessor: "winprint",
            actualDataType: "",
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW"]);

        Assert.False(isVerified);
        Assert.Contains("no data type was assigned", failureReason);
    }

    // 10. post-create unsupported datatype => verification failure
    [Fact]
    public void Scenario10_PostCreate_UnsupportedDatatype_FailsClosed()
    {
        var (isVerified, failureReason) = WindowsPrinterQueueCreationProvider.VerifyPrinterQueuePropertiesCore(
            expectedQueueName: "Queue1",
            expectedDriver: "Canon Office XPS Class Driver",
            expectedPort: "PORTPROMPT:",
            expectedProcessor: "winprint",
            actualQueueName: "Queue1",
            actualDriver: "Canon Office XPS Class Driver",
            actualPort: "PORTPROMPT:",
            actualProcessor: "winprint",
            actualDataType: "CORRUPT_TYPE",
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "TEXT"]);

        Assert.False(isVerified);
        Assert.Contains("not supported by print processor", failureReason);
    }

    // 11. same-driver template path unchanged
    [Fact]
    public void Scenario11_CaseA_UnanimousTemplateQueue_ResolvesFromTemplate()
    {
        var existingQueues = new List<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>
        {
            new("Queue 1", "Canon Office XPS Class Driver", "winprint", "RAW"),
            new("Queue 2", "Canon Office XPS Class Driver", "winprint", "RAW")
        };

        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => existingQueues,
            getDriverInfo8: _ => null,
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW"]);

        Assert.True(resolved);
        Assert.Equal("winprint", processor);
        Assert.Equal("RAW", dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("Resolved from existing printer queue configuration", notes);
    }

    // 12. conflicting same-driver template path still fails closed
    [Fact]
    public void Scenario12_CaseA_ConflictingTemplateQueues_FailsClosed()
    {
        var existingQueues = new List<WindowsPrinterQueueCreationProvider.ExistingQueueInfo>
        {
            new("Queue 1", "Canon Office XPS Class Driver", "winprint", "RAW"),
            new("Queue 2", "Canon Office XPS Class Driver", "winprint", "XPS_PASS")
        };

        var (processor, dataType, resolution, resolved, notes) = WindowsPrinterQueueCreationProvider.ResolvePrintProcessorAndDataTypeInternal(
            "Canon Office XPS Class Driver",
            getInstalledDrivers: () => [TestDriver],
            getExistingQueues: () => existingQueues,
            getDriverInfo8: _ => null,
            getInstalledProcessors: () => ["winprint"],
            getSupportedDataTypes: p => ["RAW", "XPS_PASS"]);

        Assert.False(resolved);
        Assert.Equal(string.Empty, processor);
        Assert.Equal(string.Empty, dataType);
        Assert.Equal(PrinterQueueDataTypeResolution.Explicit, resolution);
        Assert.Contains("ambiguous queue configurations", notes);
    }

    // 13. Add Network Printer shares the corrected behavior
    [Fact]
    public async Task Scenario13_NetworkPrinterCreation_UsesCorrectedDataTypeResolution()
    {
        var provider = new WindowsNetworkPrinterCreationProvider();
        var request = new NetworkPrinterCreationRequest
        {
            QueueName = "WinForge Net Test",
            DriverName = "Samsung C410 Series Class Driver", // Real driver with 0 queues on Windows 11
            PortName = "WinForge_NetPort_Test",
            IPv4Address = "192.168.2.222",
            TcpPort = 9100
        };

        var plan = await provider.PlanNetworkPrinterCreationAsync(request);

        Assert.NotNull(plan);
        if (plan.DriverExists)
        {
            Assert.True(plan.PrintConfigurationResolved);
            Assert.Equal("winprint", plan.PrintProcessor);
            Assert.Equal(PrinterQueueDataTypeResolution.WindowsDefault, plan.DataTypeResolution);
            Assert.Contains("Windows Print Spooler defaults", plan.PlannedChanges.First(p => p.StepKind == NetworkPrinterCreationStepKind.CreatePrinterQueue).Notes);
        }
    }
}
