namespace WinForge.Core.Printing;

/// <summary>
/// Immutable representation of a printer paper format and dimensions.
/// </summary>
public sealed record PrinterPaperSize
{
    public required short RawKind { get; init; }
    public required string Name { get; init; }
    public int? WidthTenthsOfMm { get; init; }
    public int? LengthTenthsOfMm { get; init; }
    public bool IsStandard { get; init; }

    public double? WidthMm => WidthTenthsOfMm.HasValue ? WidthTenthsOfMm.Value / 10.0 : null;
    public double? LengthMm => LengthTenthsOfMm.HasValue ? LengthTenthsOfMm.Value / 10.0 : null;

    public string? DimensionsDisplay
    {
        get
        {
            if (WidthMm.HasValue && LengthMm.HasValue)
            {
                return $"{WidthMm.Value:0.#} × {LengthMm.Value:0.#} mm";
            }

            return null;
        }
    }
}
