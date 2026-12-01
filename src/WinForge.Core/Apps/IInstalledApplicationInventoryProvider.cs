namespace WinForge.Core.Apps;

public sealed record ApplicationInventoryError(string Source, string Location, string Message, int? ErrorCode = null);

public sealed record ApplicationInventoryResult(
    IReadOnlyList<InstalledApplication> Applications,
    IReadOnlyList<ApplicationInventoryError> Errors,
    DateTimeOffset CollectedAt)
{
    public bool IsPartial => Errors.Count > 0;
}

/// <summary>Read-only discovery. Providers preserve source identities and report recoverable failures.</summary>
public interface IInstalledApplicationInventoryProvider
{
    Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default);
}
