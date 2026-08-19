namespace WinForge.Core.Printing;

/// <summary>
/// Immutable read-only snapshot of standard PrintTicket settings without referencing System.Printing types.
/// </summary>
public sealed record PrintTicketSnapshot
{
    public string? PageMediaSize { get; init; }
    public string? PageMediaType { get; init; }
    public string? InputBin { get; init; }
    public string? Duplexing { get; init; }
    public string? OutputColor { get; init; }
    public string? PageOrientation { get; init; }
    public int? CopyCount { get; init; }
    public bool IsAvailable { get; init; }
}

/// <summary>
/// Composite model capturing queue default and per-user PrintTicket states alongside PrintCapabilities.
/// </summary>
public sealed record PrintTicketDiagnosticsSnapshot
{
    public PrintTicketSnapshot? DefaultPrintTicket { get; init; }
    public PrintTicketSnapshot? UserPrintTicket { get; init; }
    public IReadOnlyList<string> PageMediaSizeCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> PageMediaTypeCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> InputBinCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> DuplexingCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> OutputColorCapabilities { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> DiagnosticWarnings { get; init; } = Array.Empty<string>();

    public bool IsAvailable => (DefaultPrintTicket?.IsAvailable == true) || (UserPrintTicket?.IsAvailable == true);
}
