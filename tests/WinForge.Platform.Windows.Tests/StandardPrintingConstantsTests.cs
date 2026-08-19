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

    [Fact]
    public void PrinterMediaType_DistinguishesStandardSemanticFromDriverDisplayName()
    {
        var media = new PrinterMediaType
        {
            RawId = 1,
            StandardName = "Standard / Plain Paper",
            DriverName = "Plain Paper 1",
            IsStandard = true
        };

        Assert.Equal(1u, media.RawId);
        Assert.Equal("Standard / Plain Paper", media.StandardName);
        Assert.Equal("Plain Paper 1", media.DriverName);
        Assert.Equal("Plain Paper 1", media.DisplayName);
        Assert.True(media.IsStandard);
    }
}
