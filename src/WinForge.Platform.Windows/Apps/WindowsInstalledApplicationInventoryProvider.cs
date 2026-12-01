using System.IO;
using System.Security;
using Microsoft.Win32;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

/// <summary>
/// Uninstall-registry registrations from HKLM and the process user's HKCU only.
/// Not a complete WinGet/MSIX/UWP inventory. Never invokes Windows Installer or uninstall commands.
/// </summary>
public sealed class WindowsInstalledApplicationInventoryProvider : IInstalledApplicationInventoryProvider
{
    internal const string Source = "Windows.UninstallRegistry";
    internal const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private readonly IReadOnlyRegistry _registry;
    private readonly bool _is64BitOperatingSystem;

    public WindowsInstalledApplicationInventoryProvider() : this(new ReadOnlyRegistry(), Environment.Is64BitOperatingSystem) { }

    internal WindowsInstalledApplicationInventoryProvider(IReadOnlyRegistry registry, bool is64BitOperatingSystem)
    {
        _registry = registry;
        _is64BitOperatingSystem = is64BitOperatingSystem;
    }

    public Task<ApplicationInventoryResult> CollectAsync(CancellationToken cancellationToken = default) =>
        Task.Run(() => Collect(cancellationToken), cancellationToken);

    private ApplicationInventoryResult Collect(CancellationToken token)
    {
        var collectedAt = DateTimeOffset.UtcNow;
        var applications = new List<InstalledApplication>();
        var errors = new List<ApplicationInventoryError>();
        var identities = new HashSet<ApplicationRegistrationIdentity>();

        foreach (var location in GetLocations(_is64BitOperatingSystem))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var hive = _registry.OpenBaseKey(location.Hive, location.View);
                using var root = hive.OpenSubKey(UninstallPath);
                if (root is null) continue; // An absent uninstall root is a valid empty source.
                foreach (var name in root.GetSubKeyNames().Order(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    string path = $"{location.HiveName}\\{UninstallPath}\\{name} [{location.IdentityView}]";
                    try
                    {
                        using var key = root.OpenSubKey(name);
                        if (key is null)
                        {
                            errors.Add(new(Source, path, "Registration disappeared or could not be opened."));
                            continue;
                        }
                        var application = Parse(location, name, key, collectedAt, errors, token);
                        if (application is not null && identities.Add(application.Identity)) applications.Add(application);
                    }
                    catch (Exception ex) when (IsReadFailure(ex))
                    {
                        errors.Add(Error(path, ex));
                    }
                }
            }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                errors.Add(Error($"{location.HiveName}\\{UninstallPath} [{location.IdentityView}]", ex));
            }
        }
        token.ThrowIfCancellationRequested();
        return new(applications.ToArray(), errors.ToArray(), collectedAt);
    }

    internal static IReadOnlyList<RegistryInventoryLocation> GetLocations(bool is64BitOperatingSystem) =>
        is64BitOperatingSystem
            ? [new(RegistryHive.LocalMachine, RegistryView.Registry64), new(RegistryHive.LocalMachine, RegistryView.Registry32),
               new(RegistryHive.CurrentUser, RegistryView.Registry64)]
            : [new(RegistryHive.LocalMachine, RegistryView.Registry32), new(RegistryHive.CurrentUser, RegistryView.Registry32)];

    private static InstalledApplication? Parse(RegistryInventoryLocation location, string name, IReadOnlyRegistryKey key,
        DateTimeOffset collectedAt, List<ApplicationInventoryError> errors, CancellationToken token)
    {
        var registryLocation = new ApplicationRegistryLocation(location.HiveName, $"{UninstallPath}\\{name}", location.IdentityView);
        string path = $"{registryLocation.Hive}\\{registryLocation.KeyPath} [{registryLocation.View}]";
        object? Read(string valueName)
        {
            token.ThrowIfCancellationRequested();
            try { return key.GetValue(valueName); }
            catch (Exception ex) when (IsReadFailure(ex))
            {
                errors.Add(Error($"{path}\\{valueName}", ex));
                return null;
            }
        }
        string? Text(string valueName) => Read(valueName) is string text && !string.IsNullOrWhiteSpace(text) ? text : null;

        string? displayName = Text("DisplayName");
        if (displayName is null) return null;
        if (Read("SystemComponent") is int component && component == 1) return null;
        string? releaseType = Text("ReleaseType");
        // Exact registration markers only; never infer updates/components from the display name.
        if (releaseType is not null && UpdateReleaseTypes.Contains(releaseType)) return null;

        object? size = Read("EstimatedSize");
        object? installer = Read("WindowsInstaller");
        return new(new(Source, path.ToUpperInvariant()), displayName, Text("DisplayVersion"), Text("Publisher"), location.Scope,
            new InstalledApplicationMetadata
            {
                RegistryLocation = registryLocation,
                InstallLocation = Text("InstallLocation"),
                InstallDate = Text("InstallDate"),
                EstimatedSizeKb = size is int dword ? (long)unchecked((uint)dword) : null,
                InformationUrl = Text("URLInfoAbout"),
                WindowsInstaller = installer is int flag && (flag == 0 || flag == 1) ? flag == 1 : null
            }, collectedAt);
    }

    private static readonly HashSet<string> UpdateReleaseTypes = new(StringComparer.OrdinalIgnoreCase)
        { "Update", "Hotfix", "Security Update", "Update Rollup", "Service Pack" };

    private static bool IsReadFailure(Exception ex) => ex is UnauthorizedAccessException or SecurityException or IOException;
    private static ApplicationInventoryError Error(string path, Exception ex) =>
        new(Source, path, ex is UnauthorizedAccessException or SecurityException ? "Registry access denied." : "Registry read failed.", ex.HResult);
}

internal sealed record RegistryInventoryLocation(RegistryHive Hive, RegistryView View)
{
    public string HiveName => Hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";
    // HKCU\Software is shared on supported Windows; never read it once per view.
    public string IdentityView => Hive == RegistryHive.CurrentUser ? "Shared" : View.ToString();
    public InstallationScope Scope => Hive == RegistryHive.LocalMachine ? InstallationScope.Machine : InstallationScope.CurrentUser;
}
