using WinForge.Core.Printing;

namespace WinForge.Modules.Printers.Tests.Fakes;

internal sealed class FakePrinterDiagnosticPrintProvider : IPrinterDiagnosticPrintProvider
{
    public DiagnosticPrintValidationResult? ValidationResult { get; set; }
    public DiagnosticPrintResult? PrintResult { get; set; }
    public Exception? ValidationException { get; set; }
    public Exception? PrintException { get; set; }
    public int ValidateCallCount { get; private set; }
    public int PrintCallCount { get; private set; }
    public DiagnosticPrintRequest? LastValidatedRequest { get; private set; }
    public DiagnosticPrintRequest? LastPrintedRequest { get; private set; }

    public Task<DiagnosticPrintValidationResult> ValidateAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
    {
        ValidateCallCount++;
        LastValidatedRequest = request;

        if (ValidationException != null)
        {
            return Task.FromException<DiagnosticPrintValidationResult>(ValidationException);
        }

        return Task.FromResult(ValidationResult ?? new DiagnosticPrintValidationResult
        {
            PrinterName = request.PrinterName,
            IsValid = true,
            ConflictStatus = DiagnosticConflictStatus.NoConflict,
            Requested = request,
            Validated = request,
            SettingComparisons =
            [
                new() { SettingName = "Paper Size", RequestedValue = "ISO A4", ValidatedValue = "ISOA4", Status = DiagnosticSettingAcceptanceStatus.Accepted },
                new() { SettingName = "Orientation", RequestedValue = "Portrait", ValidatedValue = "Portrait", Status = DiagnosticSettingAcceptanceStatus.Accepted },
                new() { SettingName = "Duplex Mode", RequestedValue = "One-sided (Simplex)", ValidatedValue = "OneSided", Status = DiagnosticSettingAcceptanceStatus.Accepted },
                new() { SettingName = "Input Source", RequestedValue = "Auto Select", ValidatedValue = "AutoSelect", Status = DiagnosticSettingAcceptanceStatus.Accepted },
                new() { SettingName = "Media Type", RequestedValue = "Auto Select", ValidatedValue = "AutoSelect", Status = DiagnosticSettingAcceptanceStatus.Accepted },
                new() { SettingName = "Copies", RequestedValue = "1 copy", ValidatedValue = "1 copy", Status = DiagnosticSettingAcceptanceStatus.Accepted }
            ]
        });
    }

    public Task<DiagnosticPrintResult> PrintAsync(DiagnosticPrintRequest request, CancellationToken cancellationToken = default)
    {
        PrintCallCount++;
        LastPrintedRequest = request;

        if (PrintException != null)
        {
            return Task.FromException<DiagnosticPrintResult>(PrintException);
        }

        return Task.FromResult(PrintResult ?? new DiagnosticPrintResult
        {
            PrinterName = request.PrinterName,
            JobName = "WinForge Diagnostic Probe",
            IsSuccess = true,
            Timestamp = DateTimeOffset.Now
        });
    }
}
