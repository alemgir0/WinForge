using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace WinForge.App.Presentation;

/// <summary>
/// Converts a boolean value to <see cref="Visibility.Collapsed"/> when true, and <see cref="Visibility.Visible"/> when false.
/// </summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool isTrue = value is true;
        return isTrue ? Visibility.Collapsed : Visibility.Visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is Visibility visibility && visibility == Visibility.Collapsed;
    }
}

/// <summary>
/// Converts a string to <see cref="Visibility.Visible"/> when non-null and not whitespace,
/// and <see cref="Visibility.Collapsed"/> when null, empty, whitespace, or non-string.
/// </summary>
public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is string text && !string.IsNullOrWhiteSpace(text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Converts a boolean value to "Yes" when true and "No" when false or non-boolean.
/// </summary>
public sealed class BooleanToYesNoConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        return value is true ? "Yes" : "No";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Converts <see cref="PrinterStatusSeverity"/> to an appropriate subtle background Brush.
/// </summary>
public sealed class SeverityToBackgroundBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush NormalBg = new(Color.FromRgb(0xF5, 0xF5, 0xF5)); // subtle neutral gray
    private static readonly SolidColorBrush WarningBg = new(Color.FromRgb(0xFF, 0xF4, 0xCE)); // soft amber
    private static readonly SolidColorBrush ErrorBg = new(Color.FromRgb(0xFD, 0xE7, 0xE9)); // soft red / problem
    private static readonly SolidColorBrush InfoBg = new(Color.FromRgb(0xEB, 0xF3, 0xFC)); // soft blue

    static SeverityToBackgroundBrushConverter()
    {
        NormalBg.Freeze();
        WarningBg.Freeze();
        ErrorBg.Freeze();
        InfoBg.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is PrinterStatusSeverity severity)
        {
            return severity switch
            {
                PrinterStatusSeverity.Normal => NormalBg,
                PrinterStatusSeverity.Warning => WarningBg,
                PrinterStatusSeverity.Error => ErrorBg,
                PrinterStatusSeverity.Info => InfoBg,
                _ => NormalBg
            };
        }

        return NormalBg;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Converts <see cref="PrinterStatusSeverity"/> to appropriate high-contrast text Brush.
/// </summary>
public sealed class SeverityToForegroundBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush NormalFg = new(Color.FromRgb(0x40, 0x40, 0x40)); // dark neutral gray
    private static readonly SolidColorBrush WarningFg = new(Color.FromRgb(0x8A, 0x3B, 0x00)); // dark amber
    private static readonly SolidColorBrush ErrorFg = new(Color.FromRgb(0xA8, 0x00, 0x00)); // dark red
    private static readonly SolidColorBrush InfoFg = new(Color.FromRgb(0x00, 0x5A, 0x9E)); // dark blue

    static SeverityToForegroundBrushConverter()
    {
        NormalFg.Freeze();
        WarningFg.Freeze();
        ErrorFg.Freeze();
        InfoFg.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is PrinterStatusSeverity severity)
        {
            return severity switch
            {
                PrinterStatusSeverity.Normal => NormalFg,
                PrinterStatusSeverity.Warning => WarningFg,
                PrinterStatusSeverity.Error => ErrorFg,
                PrinterStatusSeverity.Info => InfoFg,
                _ => NormalFg
            };
        }

        return NormalFg;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Converts <see cref="PrinterStatusSeverity"/> to subtle border Brush.
/// </summary>
public sealed class SeverityToBorderBrushConverter : IValueConverter
{
    private static readonly SolidColorBrush NormalBorder = new(Color.FromRgb(0xDC, 0xDC, 0xDC));
    private static readonly SolidColorBrush WarningBorder = new(Color.FromRgb(0xF0, 0xD8, 0xA8));
    private static readonly SolidColorBrush ErrorBorder = new(Color.FromRgb(0xE8, 0xA0, 0xA0));
    private static readonly SolidColorBrush InfoBorder = new(Color.FromRgb(0xC7, 0xE0, 0xF4));

    static SeverityToBorderBrushConverter()
    {
        NormalBorder.Freeze();
        WarningBorder.Freeze();
        ErrorBorder.Freeze();
        InfoBorder.Freeze();
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is PrinterStatusSeverity severity)
        {
            return severity switch
            {
                PrinterStatusSeverity.Normal => NormalBorder,
                PrinterStatusSeverity.Warning => WarningBorder,
                PrinterStatusSeverity.Error => ErrorBorder,
                PrinterStatusSeverity.Info => InfoBorder,
                _ => NormalBorder
            };
        }

        return NormalBorder;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
