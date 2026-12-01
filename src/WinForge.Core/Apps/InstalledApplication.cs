namespace WinForge.Core.Apps;

public enum InstallationScope { Machine, CurrentUser }

/// <summary>A source's registration identity, never a guessed package/catalog identifier.</summary>
public sealed record ApplicationRegistrationIdentity(string Source, string Id);

/// <summary>Registry provenance; View describes the registry, not executable architecture.</summary>
public sealed record ApplicationRegistryLocation(string Hive, string KeyPath, string View);

public sealed record InstalledApplicationMetadata
{
    public ApplicationRegistryLocation? RegistryLocation { get; init; }
    public string? InstallLocation { get; init; }
    // Raw installer-reported date; may describe servicing rather than original installation.
    public string? InstallDate { get; init; }
    public long? EstimatedSizeKb { get; init; }
    public string? InformationUrl { get; init; }
    public bool? WindowsInstaller { get; init; }
}

public sealed record InstalledApplication(
    ApplicationRegistrationIdentity Identity,
    string DisplayName,
    string? DisplayVersion,
    string? Publisher,
    InstallationScope Scope,
    InstalledApplicationMetadata Metadata,
    DateTimeOffset CollectedAt);
