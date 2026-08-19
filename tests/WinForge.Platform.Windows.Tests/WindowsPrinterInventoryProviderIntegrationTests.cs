using System.Diagnostics;
using WinForge.Platform.Windows.Printing;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsPrinterInventoryProviderIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public WindowsPrinterInventoryProviderIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [WindowsIntegrationFact]
    public async Task GetPrintersAsync_WhenOptedIn_EnumeratesRealWindowsPrintersSafely()
    {
        // 1. Instantiate the real native Windows provider (read-only)
        var provider = new WindowsPrinterInventoryProvider();

        var stopwatch = Stopwatch.StartNew();
        var printers = await provider.GetPrintersAsync();
        stopwatch.Stop();

        _output.WriteLine($"Enumeration completed in {stopwatch.ElapsedMilliseconds} ms. Discovered {printers.Count} printer queue(s).");

        // 2. Conservative assertions
        Assert.NotNull(printers);

        int defaultCount = 0;
        foreach (var printer in printers)
        {
            Assert.False(string.IsNullOrWhiteSpace(printer.Name), "Printer queue Name must not be null or whitespace.");
            Assert.True(printer.JobCount >= 0, $"JobCount must be non-negative (found {printer.JobCount}).");

            if (printer.IsDefault)
            {
                defaultCount++;
            }

            _output.WriteLine($" - Printer: '{printer.Name}' | IsDefault: {printer.IsDefault} | Driver: '{printer.DriverName ?? "<none>"}' | Port: '{printer.PortName ?? "<none>"}' | Jobs: {printer.JobCount} | Status: {printer.Status}");
        }

        // At most one printer may be marked IsDefault
        Assert.InRange(defaultCount, 0, 1);
    }
}
