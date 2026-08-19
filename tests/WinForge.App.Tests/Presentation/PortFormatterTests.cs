using WinForge.App.Presentation;

namespace WinForge.App.Tests.Presentation;

public sealed class PortFormatterTests
{
    [Theory]
    [InlineData("WSD-ee88a81b-c38f-4b8a-b6d5-6996a294e925", "WSD · ee88a81b…")]
    [InlineData("WSD-1ed0491a-8824-4c55-af98-24285b9aab95", "WSD · 1ed0491a…")]
    [InlineData("WSD-82542187-2e88-4668-ab27-46b3a40e0d5f", "WSD · 82542187…")]
    [InlineData("WSD-1c8d171c-c317-48c0-bbf1-fb4e73cae6c5", "WSD · 1c8d171c…")]
    [InlineData("wsd-abcdef12-3456-7890-abcd-ef1234567890", "WSD · abcdef12…")]
    public void Format_CompactsWsdGuidPorts(string rawPort, string expectedDisplay)
    {
        var result = PortFormatter.Format(rawPort);
        Assert.Equal(expectedDisplay, result);
    }

    [Theory]
    [InlineData("PORTPROMPT:", "PORTPROMPT")]
    [InlineData("portprompt:", "PORTPROMPT")]
    [InlineData("PORTPROMPT", "PORTPROMPT")]
    public void Format_FormatsPortPrompt(string rawPort, string expectedDisplay)
    {
        var result = PortFormatter.Format(rawPort);
        Assert.Equal(expectedDisplay, result);
    }

    [Theory]
    [InlineData("nul:", "NUL")]
    [InlineData("NUL:", "NUL")]
    [InlineData("nul", "NUL")]
    public void Format_FormatsNulPort(string rawPort, string expectedDisplay)
    {
        var result = PortFormatter.Format(rawPort);
        Assert.Equal(expectedDisplay, result);
    }

    [Theory]
    [InlineData("192.168.1.50")]
    [InlineData("IP_10.0.0.100")]
    [InlineData("USB001")]
    [InlineData("SECURE_PORT")]
    [InlineData("Standard_TCP_Port")]
    public void Format_PreservesStandardPorts(string rawPort)
    {
        var result = PortFormatter.Format(rawPort);
        Assert.Equal(rawPort, result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Format_HandlesNullOrWhitespace(string? rawPort)
    {
        var result = PortFormatter.Format(rawPort);
        Assert.Equal(string.Empty, result);
    }
}
