using System.Globalization;
using System.IO;
using System.Security;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WinForge.Core.WindowsConfig;
using WinForge.Platform.Windows.Security;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.WindowsConfig;

public sealed partial class WindowsRegistryStore : IWindowsRegistryStore
{
    private static readonly string[] ForbiddenPathFragments =
    [
        @"Windows Defender",
        @"Microsoft\Windows\CurrentVersion\Policies\System",
        "WindowsFirewall",
        @"SharedAccess\Parameters\FirewallPolicy",
        "SmartScreen",
        @"SYSTEM\CurrentControlSet\Services",
        @"Control\SecurityProviders\SCHANNEL",
        @"Control\Lsa",
        "SystemCertificates",
        @"CurrentVersion\Internet Settings"
    ];

    public WindowsEnvironmentContext GetEnvironmentContext()
    {
        int build = Environment.OSVersion.Version.Build;
        string edition = "Unknown";
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", writable: false);
            if (key is not null)
            {
                if (int.TryParse(key.GetValue("CurrentBuildNumber") as string, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                    build = parsed;
                edition = WindowsSystemInventoryProvider.NormalizeOsEdition(key.GetValue("EditionID") as string);
            }
        }
        catch
        {
            // Keep safe fallbacks.
        }

        return new WindowsEnvironmentContext(build, edition, WindowsPrivilegeProbe.IsCurrentProcessAdministrator());
    }

    public RegistryValueSnapshot ReadValue(
        RegistryHiveScope hive,
        string keyPath,
        string valueName,
        TweakRegistryValueKind expectedKind)
    {
        try
        {
            RegistryKey root = OpenHiveRoot(hive);
            using RegistryKey? key = root.OpenSubKey(keyPath, writable: false);
            if (key is null)
            {
                return new RegistryValueSnapshot(hive, keyPath, valueName, KeyExists: false, ValueExists: false, null, expectedKind);
            }

            string? nameArg = string.IsNullOrEmpty(valueName) ? null : valueName;
            object? raw = key.GetValue(nameArg, defaultValue: null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
            {
                return new RegistryValueSnapshot(hive, keyPath, valueName, KeyExists: true, ValueExists: false, null, expectedKind);
            }

            RegistryValueKind actualKind = key.GetValueKind(nameArg);
            bool kindCompatible = expectedKind switch
            {
                TweakRegistryValueKind.DWord => actualKind == RegistryValueKind.DWord,
                TweakRegistryValueKind.String => actualKind == RegistryValueKind.String,
                _ => false
            };

            string? serialized = kindCompatible ? TrySerializeRegistryValue(raw, expectedKind) : null;
            return new RegistryValueSnapshot(hive, keyPath, valueName, KeyExists: true, ValueExists: true, serialized, expectedKind);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException)
        {
            return new RegistryValueSnapshot(hive, keyPath, valueName, KeyExists: false, ValueExists: false, null, expectedKind, AccessDenied: true);
        }
        catch (IOException)
        {
            return new RegistryValueSnapshot(hive, keyPath, valueName, KeyExists: false, ValueExists: false, null, expectedKind);
        }
    }

    internal static string? TrySerializeRegistryValue(object raw, TweakRegistryValueKind expectedKind) => expectedKind switch
    {
        TweakRegistryValueKind.DWord => raw is int intValue ? intValue.ToString(CultureInfo.InvariantCulture) : null,
        TweakRegistryValueKind.String => raw as string,
        _ => null
    };

    public void WriteValue(
        RegistryHiveScope hive,
        string keyPath,
        string valueName,
        TweakRegistryValueKind kind,
        string serializedValue)
    {
        EnsureWritableKeyAllowed(keyPath);

        RegistryKey root = OpenHiveRoot(hive);
        using RegistryKey key = root.CreateSubKey(keyPath, writable: true)
            ?? throw new IOException($"Failed to open or create registry subkey '{keyPath}'.");

        string? nameArg = string.IsNullOrEmpty(valueName) ? null : valueName;
        if (kind == TweakRegistryValueKind.DWord)
        {
            int intVal = int.Parse(serializedValue, CultureInfo.InvariantCulture);
            key.SetValue(nameArg, intVal, RegistryValueKind.DWord);
        }
        else
        {
            key.SetValue(nameArg, serializedValue ?? "", RegistryValueKind.String);
        }
    }

    public void DeleteValue(RegistryHiveScope hive, string keyPath, string valueName)
    {
        EnsureWritableKeyAllowed(keyPath);

        RegistryKey root = OpenHiveRoot(hive);
        using RegistryKey? key = root.OpenSubKey(keyPath, writable: true);
        if (key is null)
            return;

        string nameArg = NormalizeDeleteValueName(valueName);
        key.DeleteValue(nameArg, throwOnMissingValue: false);
    }

    internal static string NormalizeDeleteValueName(string? valueName) => valueName ?? string.Empty;

    public void DeleteSubKeyTreeIfCreated(RegistryHiveScope hive, string keyPath)
    {
        EnsureWritableKeyAllowed(keyPath);

        if (hive != RegistryHiveScope.CurrentUser)
            throw new SecurityException("Recursive subkey deletion on rollback is strictly limited to HKCU.");

        RegistryKey root = OpenHiveRoot(hive);
        root.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);

        int lastSlash = keyPath.LastIndexOf('\\');
        if (lastSlash <= 0)
            return;

        string parentPath = keyPath[..lastSlash];
        string parentLeaf = parentPath[(parentPath.LastIndexOf('\\') + 1)..];
        if (!GuidLeafRegex().IsMatch(parentLeaf))
            return;

        bool canDeleteEmptyParent;
        using (RegistryKey? parent = root.OpenSubKey(parentPath, writable: false))
        {
            canDeleteEmptyParent = parent is not null && parent.ValueCount == 0 && parent.SubKeyCount == 0;
        }

        if (canDeleteEmptyParent)
        {
            root.DeleteSubKey(parentPath, throwOnMissingSubKey: false);
        }
    }

    internal static bool IsForbiddenSecurityKeyPath(string keyPath)
    {
        if (string.IsNullOrWhiteSpace(keyPath) || keyPath.Contains('/'))
            return true;

        string normalized = keyPath.Trim();
        if (normalized.Split('\\').Any(segment => segment is "" or "." or ".."))
            return true;

        foreach (string fragment in ForbiddenPathFragments)
        {
            if (normalized.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void EnsureWritableKeyAllowed(string keyPath)
    {
        if (IsForbiddenSecurityKeyPath(keyPath))
            throw new SecurityException($"Registry path '{keyPath}' is protected by WinForge security policy.");
    }

    private static RegistryKey OpenHiveRoot(RegistryHiveScope hive) => hive switch
    {
        RegistryHiveScope.CurrentUser => Registry.CurrentUser,
        RegistryHiveScope.LocalMachine => Registry.LocalMachine,
        _ => throw new ArgumentOutOfRangeException(nameof(hive))
    };

    [GeneratedRegex(@"^\{[0-9A-Fa-f]{8}-([0-9A-Fa-f]{4}-){3}[0-9A-Fa-f]{12}\}$")]
    private static partial Regex GuidLeafRegex();
}
