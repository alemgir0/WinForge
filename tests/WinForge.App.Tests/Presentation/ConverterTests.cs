using System.Globalization;
using System.Windows;
using WinForge.App.Presentation;
using Xunit;

namespace WinForge.App.Tests.Presentation;

public sealed class ConverterTests
{
    [Theory]
    [InlineData(null, Visibility.Collapsed)]
    [InlineData("", Visibility.Collapsed)]
    [InlineData("   ", Visibility.Collapsed)]
    [InlineData("\t\n", Visibility.Collapsed)]
    [InlineData("Valid text", Visibility.Visible)]
    [InlineData("a", Visibility.Visible)]
    [InlineData(123, Visibility.Collapsed)]
    public void StringNotEmptyToVisibilityConverter_ConvertsCorrectly(object? input, Visibility expected)
    {
        var converter = new StringNotEmptyToVisibilityConverter();
        var result = converter.Convert(input, typeof(Visibility), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void StringNotEmptyToVisibilityConverter_ConvertBack_ThrowsNotSupportedException()
    {
        var converter = new StringNotEmptyToVisibilityConverter();
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack(Visibility.Visible, typeof(string), null, CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(true, "Yes")]
    [InlineData(false, "No")]
    [InlineData(null, "No")]
    [InlineData("other", "No")]
    public void BooleanToYesNoConverter_ConvertsCorrectly(object? input, string expected)
    {
        var converter = new BooleanToYesNoConverter();
        var result = converter.Convert(input, typeof(string), null, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void BooleanToYesNoConverter_ConvertBack_ThrowsNotSupportedException()
    {
        var converter = new BooleanToYesNoConverter();
        Assert.Throws<NotSupportedException>(() =>
            converter.ConvertBack("Yes", typeof(bool), null, CultureInfo.InvariantCulture));
    }
}
