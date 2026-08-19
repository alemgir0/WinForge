using System.Diagnostics;
using WinForge.Core.Printing;
using WinForge.Platform.Windows.Printing;
using Xunit.Abstractions;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsPrinterConfigurationProviderIntegrationTests
{
    private readonly ITestOutputHelper _output;

    public WindowsPrinterConfigurationProviderIntegrationTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [WindowsIntegrationFact]
    public async Task GetConfigurationAndCapabilitiesAsync_WhenOptedIn_QueriesRealPrintersSafely()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var configProvider = new WindowsPrinterConfigurationProvider();

        var printers = await inventoryProvider.GetPrintersAsync();
        Assert.NotNull(printers);

        _output.WriteLine($"Testing comprehensive diagnostics for {printers.Count} installed printer queue(s)...");

        foreach (var printer in printers)
        {
            var sw = Stopwatch.StartNew();
            var config = await configProvider.GetConfigurationAsync(printer.Name);
            var caps = await configProvider.GetCapabilitiesAsync(printer.Name, printer.PortName);
            var ticketDiag = await configProvider.GetPrintTicketDiagnosticsAsync(printer.Name);
            sw.Stop();

            _output.WriteLine($"\n========================================================");
            _output.WriteLine($"--- Printer: '{printer.Name}' ({sw.ElapsedMilliseconds} ms) ---");
            _output.WriteLine($"========================================================");
            _output.WriteLine($"  Port: {printer.PortName ?? "<none>"}");
            _output.WriteLine($"  Driver: {printer.DriverName ?? "<none>"}");
            _output.WriteLine($"  Status: {printer.Status} | Jobs: {printer.JobCount}");
            _output.WriteLine($"  Has DEVMODE: {config.HasDevMode} (Size: {config.PublicDevModeSize} bytes, Extra: {config.DriverPrivateDataSize} bytes, Fields: 0x{(uint)config.Fields:X8})");

            _output.WriteLine($"\n  [DEVMODE Active Settings]");
            _output.WriteLine($"    Orientation:     {config.Orientation}");
            _output.WriteLine($"    dmPaperSize:     {config.Paper?.RawKind} ({config.Paper?.Name}) | Dim: {config.Paper?.DimensionsDisplay ?? "<none>"}");
            _output.WriteLine($"    dmFormName:      {config.FormName ?? "<unspecified>"}");
            _output.WriteLine($"    dmMediaType:     {config.MediaType?.RawId} ({config.MediaType?.StandardName}) | DriverName: {config.MediaType?.DriverName ?? "<none>"}");
            _output.WriteLine($"    dmDefaultSource: {config.InputSource?.RawId} (Standard Win32 semantic: {config.InputSource?.StandardName}) | DriverName: {config.InputSource?.DriverName ?? "<none>"}");
            _output.WriteLine($"    Duplex:          {config.Duplex}");
            _output.WriteLine($"    Color:           {config.Color}");
            _output.WriteLine($"    Copies:          {config.Copies} | Scale: {config.Scale}%");

            _output.WriteLine($"\n  [DeviceCapabilities]");
            _output.WriteLine($"    Duplex: {caps.SupportsDuplex} | Color: {caps.SupportsColor} | Collate: {caps.SupportsCollate} | Max Copies: {caps.MaxCopies}");
            _output.WriteLine($"    DC_MEDIAREADY ({caps.ReadyMediaForms.Count}): {string.Join(", ", caps.ReadyMediaForms)}");
            _output.WriteLine($"    DC_MEDIATYPES ({caps.SupportedMediaTypes.Count}): {string.Join(", ", caps.SupportedMediaTypes.Select(m => $"{m.DisplayName} [ID {m.RawId}, Std: {m.StandardName}]"))}");
            _output.WriteLine($"    DC_PAPERS ({caps.SupportedPaperSizes.Count}): {string.Join(", ", caps.SupportedPaperSizes.Take(6).Select(p => p.Name))}{(caps.SupportedPaperSizes.Count > 6 ? "..." : "")}");
            _output.WriteLine($"    DC_BINS ({caps.SupportedInputSources.Count}): {string.Join(", ", caps.SupportedInputSources.Select(t => $"{t.DisplayName} [ID {t.RawId}, Std: {t.StandardName}]"))}");

            _output.WriteLine($"\n  [System.Printing PrintTicket Diagnostics]");
            if (ticketDiag != null && ticketDiag.IsAvailable)
            {
                if (ticketDiag.DefaultPrintTicket != null && ticketDiag.DefaultPrintTicket.IsAvailable)
                {
                    _output.WriteLine($"    Queue DefaultPrintTicket:");
                    _output.WriteLine($"      PageMediaSize: {ticketDiag.DefaultPrintTicket.PageMediaSize ?? "<none>"}");
                    _output.WriteLine($"      PageMediaType: {ticketDiag.DefaultPrintTicket.PageMediaType ?? "<none>"}");
                    _output.WriteLine($"      InputBin:      {ticketDiag.DefaultPrintTicket.InputBin ?? "<none>"}");
                    _output.WriteLine($"      Duplexing:     {ticketDiag.DefaultPrintTicket.Duplexing ?? "<none>"}");
                    _output.WriteLine($"      OutputColor:   {ticketDiag.DefaultPrintTicket.OutputColor ?? "<none>"}");
                    _output.WriteLine($"      Orientation:   {ticketDiag.DefaultPrintTicket.PageOrientation ?? "<none>"}");
                }
                else
                {
                    _output.WriteLine($"    Queue DefaultPrintTicket: <Unavailable>");
                }

                if (ticketDiag.UserPrintTicket != null && ticketDiag.UserPrintTicket.IsAvailable)
                {
                    _output.WriteLine($"    User PrintTicket:");
                    _output.WriteLine($"      PageMediaSize: {ticketDiag.UserPrintTicket.PageMediaSize ?? "<none>"}");
                    _output.WriteLine($"      PageMediaType: {ticketDiag.UserPrintTicket.PageMediaType ?? "<none>"}");
                    _output.WriteLine($"      InputBin:      {ticketDiag.UserPrintTicket.InputBin ?? "<none>"}");
                    _output.WriteLine($"      Duplexing:     {ticketDiag.UserPrintTicket.Duplexing ?? "<none>"}");
                    _output.WriteLine($"      OutputColor:   {ticketDiag.UserPrintTicket.OutputColor ?? "<none>"}");
                    _output.WriteLine($"      Orientation:   {ticketDiag.UserPrintTicket.PageOrientation ?? "<none>"}");
                }
                else
                {
                    _output.WriteLine($"    User PrintTicket: <Unavailable>");
                }
            }
            else
            {
                _output.WriteLine($"    PrintTicket layer unavailable or failed.");
            }

            if (config.DiagnosticWarnings.Count > 0)
            {
                _output.WriteLine($"\n  Config Warnings: {string.Join("; ", config.DiagnosticWarnings)}");
            }
            if (caps.DiagnosticWarnings.Count > 0)
            {
                _output.WriteLine($"  Caps Warnings: {string.Join("; ", caps.DiagnosticWarnings)}");
            }
            if (ticketDiag?.DiagnosticWarnings.Count > 0)
            {
                _output.WriteLine($"  Ticket Warnings: {string.Join("; ", ticketDiag.DiagnosticWarnings)}");
            }

            Assert.Equal(printer.Name, config.PrinterName);
            Assert.Equal(printer.Name, caps.PrinterName);
        }
    }

    [WindowsIntegrationFact]
    public async Task ValidateA4JobAsync_WhenOptedIn_ValidatesRealPrintTicketsWithoutPrinting()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var printProvider = new WindowsPrinterDiagnosticPrintProvider();

        var printers = await inventoryProvider.GetPrintersAsync();
        Assert.NotNull(printers);

        _output.WriteLine($"\n=== Testing A4 Diagnostic Print Validation (Read-Only) for {printers.Count} queues ===");

        foreach (var printer in printers)
        {
            var req = DiagnosticPrintRequest.CreateStandardA4(printer.Name);
            var sw = Stopwatch.StartNew();
            var valResult = await printProvider.ValidateAsync(req);
            sw.Stop();

            _output.WriteLine($"\n--- Queue: '{printer.Name}' ({sw.ElapsedMilliseconds} ms) ---");
            _output.WriteLine($"  IsValid: {valResult.IsValid} | ConflictStatus: {valResult.ConflictStatus}");

            foreach (var comp in valResult.SettingComparisons)
            {
                _output.WriteLine($"    - {comp.SettingName,-14} | Requested: {comp.RequestedValue,-22} | Validated: {comp.ValidatedValue,-22} | Status: {comp.Status}");
                if (!string.IsNullOrWhiteSpace(comp.Notes))
                {
                    _output.WriteLine($"        Notes: {comp.Notes}");
                }
            }

            if (valResult.ValidationWarnings.Count > 0)
            {
                _output.WriteLine($"  Validation Warnings: {string.Join("; ", valResult.ValidationWarnings)}");
            }

            Assert.Equal(printer.Name, valResult.PrinterName);
        }
    }

    [WindowsIntegrationFact]
    public async Task WindowsPrinterJobMonitor_WhenOptedIn_QueriesJobIdsAndMonitorsCleanly()
    {
        var inventoryProvider = new WindowsPrinterInventoryProvider();
        var jobMonitor = new WindowsPrinterJobMonitor();

        var printers = await inventoryProvider.GetPrintersAsync();
        Assert.NotNull(printers);

        _output.WriteLine($"\n=== Testing WindowsPrinterJobMonitor (Read-Only) for {printers.Count} queues ===");

        foreach (var printer in printers)
        {
            var currentJobs = await jobMonitor.GetCurrentJobIdsAsync(printer.Name);
            _output.WriteLine($"  - Queue '{printer.Name}': {currentJobs.Count} active jobs ({string.Join(", ", currentJobs)})");

            // Test non-blocking monitoring startup and immediate cancellation
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            var sw = Stopwatch.StartNew();
            var capturedJob = await jobMonitor.WaitForNextJobAsync(printer.Name, cts.Token);
            sw.Stop();

            _output.WriteLine($"    Monitor startup and cancellation elapsed: {sw.ElapsedMilliseconds} ms (returned null: {capturedJob == null})");
            Assert.Null(capturedJob);
        }
    }
}
