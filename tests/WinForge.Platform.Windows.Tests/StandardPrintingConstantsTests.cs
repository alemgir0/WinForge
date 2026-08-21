using WinForge.Core.Printing;
using WinForge.Platform.Windows.Printing;

namespace WinForge.Platform.Windows.Tests;

public sealed class StandardPrintingConstantsTests
{
    [Theory]
    [InlineData(1, "Letter (8.5 × 11 in)", true)]
    [InlineData(9, "A4 (210 × 297 mm)", true)]
    [InlineData(8, "A3 (297 × 420 mm)", true)]
    [InlineData(11, "A5 (148 × 210 mm)", true)]
    [InlineData(5, "Legal (8.5 × 14 in)", true)]
    [InlineData(7, "Executive (7.25 × 10.5 in)", true)]
    [InlineData(70, "A6 (105 × 148 mm)", true)]
    [InlineData(256, "Custom / User Defined", false)]
    [InlineData(257, "Custom / Driver defined (ID 257)", false)]
    [InlineData(500, "Custom / Driver defined (ID 500)", false)]
    public void GetStandardPaperName_ReturnsExpectedNameAndStandardFlag(short rawKind, string expectedName, bool expectedIsStandard)
    {
        string actualName = StandardPrintingConstants.GetStandardPaperName(rawKind);
        bool isStandard = StandardPrintingConstants.IsStandardPaper(rawKind);

        Assert.Equal(expectedName, actualName);
        Assert.Equal(expectedIsStandard, isStandard);
    }

    [Theory]
    [InlineData(7, "Auto Select", true)]
    [InlineData(15, "Form Source", true)]
    [InlineData(1, "Upper / Tray 1", true)]
    [InlineData(2, "Lower / Tray 2", true)]
    [InlineData(3, "Middle Tray", true)]
    [InlineData(4, "Manual Feed", true)]
    [InlineData(5, "Envelope Feeder", true)]
    [InlineData(6, "Envelope Manual", true)]
    [InlineData(8, "Tractor Feeder", true)]
    [InlineData(9, "Small Format", true)]
    [InlineData(10, "Large Format", true)]
    [InlineData(11, "Large Capacity", true)]
    [InlineData(14, "Cassette", true)]
    [InlineData(256, "User Defined Bin", false)]
    [InlineData(257, "Custom / Driver defined (ID 257)", false)]
    [InlineData(258, "Custom / Driver defined (ID 258)", false)]
    [InlineData(260, "Custom / Driver defined (ID 260)", false)]
    public void GetStandardBinName_ReturnsExpectedNameAndStandardFlag(short rawId, string expectedName, bool expectedIsStandard)
    {
        string actualName = StandardPrintingConstants.GetStandardBinName(rawId);
        bool isStandard = StandardPrintingConstants.IsStandardBin(rawId);

        Assert.Equal(expectedName, actualName);
        Assert.Equal(expectedIsStandard, isStandard);
    }

    [Theory]
    [InlineData(1, "Standard / Plain Paper", true)]
    [InlineData(2, "Transparency", true)]
    [InlineData(3, "Glossy Paper", true)]
    [InlineData(256, "User Defined Media", false)]
    [InlineData(257, "Custom / Driver defined (ID 257)", false)]
    [InlineData(512, "Custom / Driver defined (ID 512)", false)]
    public void GetStandardMediaTypeName_ReturnsExpectedNameAndStandardFlag(uint rawId, string expectedName, bool expectedIsStandard)
    {
        string actualName = StandardPrintingConstants.GetStandardMediaTypeName(rawId);
        bool isStandard = StandardPrintingConstants.IsStandardMediaType(rawId);

        Assert.Equal(expectedName, actualName);
        Assert.Equal(expectedIsStandard, isStandard);
    }

    [Fact]
    public void PrinterInputSource_DistinguishesStandardSemanticFromDriverDisplayName()
    {
        // When driver reports "Automatically Select" for Win32 standard ID 15 (Form Source)
        var source = new PrinterInputSource
        {
            RawId = 15,
            StandardName = "Form Source",
            DriverName = "Automatically Select",
            IsStandard = true
        };

        Assert.Equal(15, source.RawId);
        Assert.Equal("Form Source", source.StandardName);
        Assert.Equal("Automatically Select", source.DriverName);
        Assert.Equal("Automatically Select", source.DisplayName); // Driver name preferred for display
        Assert.True(source.IsStandard);
    }

    [Fact]
    public void PrinterInputSource_UsesStandardNameWhenDriverNameMissing()
    {
        var source = new PrinterInputSource
        {
            RawId = 7,
            StandardName = "Auto Select",
            DriverName = null,
            IsStandard = true
        };

        Assert.Equal(7, source.RawId);
        Assert.Equal("Auto Select", source.StandardName);
        Assert.Null(source.DriverName);
        Assert.Equal("Auto Select", source.DisplayName);
    }

    [Theory]
    [InlineData(261u, "Auto Select", "Auto Select (Driver ID 261)")]
    [InlineData(1u, "Plain Paper", "Plain Paper")]
    [InlineData(1u, null, "Standard / Plain Paper")]
    [InlineData(2u, null, "Transparency")]
    [InlineData(3u, null, "Glossy Paper")]
    [InlineData(260u, "Paper (heavyweight)", "Paper (heavyweight) (Driver ID 260)")]
    [InlineData(259u, "Paper (lightweight)", "Paper (lightweight) (Driver ID 259)")]
    [InlineData(258u, "Label", "Label (Driver ID 258)")]
    [InlineData(257u, "Envelope", "Envelope (Driver ID 257)")]
    [InlineData(300u, null, "Custom / Driver defined (ID 300)")]
    public void FormatMediaType_ReturnsExpectedResolvedOrStandardName(uint rawId, string? driverName, string expected)
    {
        string actual = StandardPrintingConstants.FormatMediaType(rawId, driverName);
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData((short)7, "Auto Select", "Auto Select")]
    [InlineData((short)7, null, "Auto Select")]
    [InlineData((short)1, "Tray 1", "Tray 1")]
    [InlineData((short)257, "Multi-Purpose Tray", "Multi-Purpose Tray (Driver ID 257)")]
    [InlineData((short)258, null, "Custom / Driver defined (ID 258)")]
    public void FormatBin_ReturnsExpectedResolvedOrStandardName(short rawId, string? driverName, string expected)
    {
        string actual = StandardPrintingConstants.FormatBin(rawId, driverName);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void WinSpoolNative_PrinterAccessConstants_MatchWin32Definitions()
    {
        Assert.Equal(0x000F0000u, Native.WinSpoolNative.STANDARD_RIGHTS_REQUIRED);
        Assert.Equal(0x00000004u, Native.WinSpoolNative.PRINTER_ACCESS_ADMINISTER);
        Assert.Equal(0x00000008u, Native.WinSpoolNative.PRINTER_ACCESS_USE);
        Assert.Equal(0x000F000Cu, Native.WinSpoolNative.PRINTER_ALL_ACCESS);
        Assert.Equal(
            Native.WinSpoolNative.STANDARD_RIGHTS_REQUIRED | Native.WinSpoolNative.PRINTER_ACCESS_ADMINISTER | Native.WinSpoolNative.PRINTER_ACCESS_USE,
            Native.WinSpoolNative.PRINTER_ALL_ACCESS);
    }

    [Fact]
    public void WinSpoolNative_TcpMonConstants_MatchTcpxcvDefinitions()
    {
        Assert.Equal(0x00000001u, Native.WinSpoolNative.SERVER_ACCESS_ADMINISTER);
        Assert.Equal(0x00000002u, Native.WinSpoolNative.SERVER_ACCESS_ENUMERATE);
        Assert.Equal(
            Native.WinSpoolNative.STANDARD_RIGHTS_REQUIRED | Native.WinSpoolNative.SERVER_ACCESS_ADMINISTER | Native.WinSpoolNative.SERVER_ACCESS_ENUMERATE,
            Native.WinSpoolNative.SERVER_ALL_ACCESS);

        Assert.Equal(1u, Native.WinSpoolNative.PROTOCOL_RAWTCP_TYPE);
        Assert.Equal(2u, Native.WinSpoolNative.PROTOCOL_LPR_TYPE);

        Assert.Equal(64, Native.WinSpoolNative.MAX_PORTNAME_LEN);
        Assert.Equal(49, Native.WinSpoolNative.MAX_NETWORKNAME_LEN);
        Assert.Equal(33, Native.WinSpoolNative.MAX_SNMP_COMMUNITY_STR_LEN);
        Assert.Equal(33, Native.WinSpoolNative.MAX_QUEUENAME_LEN);
        Assert.Equal(16, Native.WinSpoolNative.MAX_IPADDR_STR_LEN);
    }

    [Fact]
    public void WinSpoolNative_TcpMonStructLayouts_MatchTcpxcvDefinitions()
    {
        // PORT_DATA_1 (964 bytes total)
        Assert.Equal(964, System.Runtime.InteropServices.Marshal.SizeOf<Native.PORT_DATA_1>());
        Assert.Equal((nint)0, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.sztPortName)));
        Assert.Equal((nint)128, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwVersion)));
        Assert.Equal((nint)132, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwProtocol)));
        Assert.Equal((nint)136, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.cbSize)));
        Assert.Equal((nint)140, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwReserved)));
        Assert.Equal((nint)144, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.sztHostAddress)));
        Assert.Equal((nint)242, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.sztSNMPCommunity)));
        Assert.Equal((nint)308, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwDoubleSpool)));
        Assert.Equal((nint)312, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.sztQueue)));
        Assert.Equal((nint)378, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.sztIPAddress)));
        Assert.Equal((nint)410, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.Reserved)));
        Assert.Equal((nint)952, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwPortNumber)));
        Assert.Equal((nint)956, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwSNMPEnabled)));
        Assert.Equal((nint)960, System.Runtime.InteropServices.Marshal.OffsetOf<Native.PORT_DATA_1>(nameof(Native.PORT_DATA_1.dwSNMPDevIndex)));

        // CONFIG_INFO_DATA_1 (132 bytes total)
        Assert.Equal(132, System.Runtime.InteropServices.Marshal.SizeOf<Native.CONFIG_INFO_DATA_1>());
        Assert.Equal((nint)0, System.Runtime.InteropServices.Marshal.OffsetOf<Native.CONFIG_INFO_DATA_1>(nameof(Native.CONFIG_INFO_DATA_1.Reserved)));
        Assert.Equal((nint)128, System.Runtime.InteropServices.Marshal.OffsetOf<Native.CONFIG_INFO_DATA_1>(nameof(Native.CONFIG_INFO_DATA_1.dwVersion)));

        // DELETE_PORT_DATA_1 (236 bytes total: 128 bytes psztPortName + 98 bytes Reserved + 2 padding + 4 bytes dwVersion + 4 bytes dwReserved)
        Assert.Equal(236, System.Runtime.InteropServices.Marshal.SizeOf<Native.DELETE_PORT_DATA_1>());
        Assert.Equal((nint)0, System.Runtime.InteropServices.Marshal.OffsetOf<Native.DELETE_PORT_DATA_1>(nameof(Native.DELETE_PORT_DATA_1.sztPortName)));
        Assert.Equal((nint)128, System.Runtime.InteropServices.Marshal.OffsetOf<Native.DELETE_PORT_DATA_1>(nameof(Native.DELETE_PORT_DATA_1.Reserved)));
        Assert.Equal((nint)228, System.Runtime.InteropServices.Marshal.OffsetOf<Native.DELETE_PORT_DATA_1>(nameof(Native.DELETE_PORT_DATA_1.dwVersion)));
        Assert.Equal((nint)232, System.Runtime.InteropServices.Marshal.OffsetOf<Native.DELETE_PORT_DATA_1>(nameof(Native.DELETE_PORT_DATA_1.dwReserved)));

        // MONITOR_INFO_2 (3 pointer fields: pName, pEnvironment, pDLLName)
        Assert.Equal(IntPtr.Size * 3, System.Runtime.InteropServices.Marshal.SizeOf<Native.MONITOR_INFO_2>());
        Assert.Equal((nint)0, System.Runtime.InteropServices.Marshal.OffsetOf<Native.MONITOR_INFO_2>(nameof(Native.MONITOR_INFO_2.pName)));
        Assert.Equal((nint)IntPtr.Size, System.Runtime.InteropServices.Marshal.OffsetOf<Native.MONITOR_INFO_2>(nameof(Native.MONITOR_INFO_2.pEnvironment)));
        Assert.Equal((nint)(IntPtr.Size * 2), System.Runtime.InteropServices.Marshal.OffsetOf<Native.MONITOR_INFO_2>(nameof(Native.MONITOR_INFO_2.pDLLName)));
    }

    [Theory]
    [InlineData("192.0.2.50", "192.0.2.50", "192.0.2.50", true)]   // 1. Both match
    [InlineData("192.0.2.50", "", "192.0.2.50", true)]             // 2. Host matches, IP empty
    [InlineData("192.0.2.50", null, "192.0.2.50", true)]           // 2b. Host matches, IP null
    [InlineData("", "192.0.2.50", "192.0.2.50", true)]             // 3. IP matches, Host empty
    [InlineData(null, "192.0.2.50", "192.0.2.50", true)]           // 3b. IP matches, Host null
    [InlineData("192.0.2.50", "10.0.0.5", "192.0.2.50", false)]    // 4. Host matches, IP conflicts
    [InlineData("10.0.0.5", "192.0.2.50", "192.0.2.50", false)]    // 5. IP matches, Host conflicts
    [InlineData("", "", "192.0.2.50", false)]                       // 6. Both empty
    [InlineData(null, null, "192.0.2.50", false)]                   // 6b. Both null
    [InlineData("printer.corp.local", "192.0.2.50", "192.0.2.50", false)] // Non-IPv4 hostname in HostAddress
    [InlineData("2001:db8::1", "192.0.2.50", "192.0.2.50", false)] // IPv6 in HostAddress
    public void IsTargetAddressVerified_EnforcesStrictNonEmptyAndAllMatchingRule(
        string? hostAddress,
        string? ipAddress,
        string requestedIp,
        bool expectedSuccess)
    {
        bool actual = WindowsTcpIpPrinterPortCreationProvider.IsTargetAddressVerified(hostAddress, ipAddress, requestedIp);
        Assert.Equal(expectedSuccess, actual);
    }
}
