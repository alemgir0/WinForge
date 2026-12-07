using WinForge.Core.WindowsConfig;

namespace WinForge.Modules.Windows;

/// <summary>
/// Curated, strictly reversible registry tweaks migrated from WinForge v1 TweakCatalog.psd1.
/// Permanently excludes security-weakening or non-reversible tweaks (DisableWindowsDefenderRealtime,
/// DisableHibernation, DisableWindowsSearch).
/// </summary>
public static class WindowsTweakCatalog
{
    public static IReadOnlySet<string> ExcludedTweakIds { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "DisableWindowsDefenderRealtime",
        "DisableHibernation",
        "DisableWindowsSearch"
    };

    public static IReadOnlyList<WindowsTweakDefinition> AllTweaks { get; } = Array.AsReadOnly(
    [
        new WindowsTweakDefinition(
            Id: "DisableTelemetry",
            Name: "Disable Diagnostic Telemetry",
            Description: "Minimizes Windows diagnostic telemetry data collection level via local Group Policy.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.Machine,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: ["Pro", "Enterprise", "Education"],
            RequiresAdmin: true,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")
            ]),
        new WindowsTweakDefinition(
            Id: "DisableAdvertisingId",
            Name: "Disable Advertising ID",
            Description: "Prevents apps from using the Windows advertising ID for personalized ads.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")
            ]),
        new WindowsTweakDefinition(
            Id: "DisableActivityHistory",
            Name: "Disable Activity History",
            Description: "Disables Windows activity feed collection and publishing.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.Machine,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: true,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableActivityFeed", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1"),
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")
            ]),
        new WindowsTweakDefinition(
            Id: "DisableBingSearch",
            Name: "Disable Start Menu Bing Suggestions",
            Description: "Turns off web search suggestions in the Start menu search box (user UX policy).",
            Category: "UI",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", TweakRegistryValueKind.DWord, "1", TweakRevertMode.DeleteValue)
            ]),
        new WindowsTweakDefinition(
            Id: "ShowFileExtensions",
            Name: "Show Known File Extensions",
            Description: "Always displays known file extensions in File Explorer.",
            Category: "UI",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "HideFileExt", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")
            ]),
        new WindowsTweakDefinition(
            Id: "ShowHiddenFiles",
            Name: "Show Hidden Files and Folders",
            Description: "Displays hidden files and directories in File Explorer.",
            Category: "UI",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "Hidden", TweakRegistryValueKind.DWord, "1", TweakRevertMode.RestorePrevious, "2")
            ]),
        new WindowsTweakDefinition(
            Id: "ShowSuperHiddenFiles",
            Name: "Show Protected OS Files",
            Description: "Displays protected operating system files in File Explorer.",
            Category: "UI",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: false,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", "ShowSuperHidden", TweakRegistryValueKind.DWord, "1", TweakRevertMode.RestorePrevious, "0")
            ]),
        new WindowsTweakDefinition(
            Id: "DisableStartupDelay",
            Name: "Disable Startup App Launch Delay",
            Description: "Removes artificial delay for desktop startup applications.",
            Category: "Performance",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: false,
            RequiresReboot: true,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", TweakRegistryValueKind.DWord, "0", TweakRevertMode.DeleteKeyIfCreated)
            ]),
        new WindowsTweakDefinition(
            Id: "AutoEndHungTasks",
            Name: "Auto-End Hung Tasks on Shutdown",
            Description: "Automatically closes unresponsive applications during user sign-out or shutdown.",
            Category: "Performance",
            RiskLevel: TweakRiskLevel.Safe,
            Scope: TweakScope.User,
            EnabledByDefault: true,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Control Panel\Desktop", "AutoEndTasks", TweakRegistryValueKind.String, "1", TweakRevertMode.RestorePrevious, "0")
            ]),
        new WindowsTweakDefinition(
            Id: "DisableLocationTracking",
            Name: "Disable System Location Tracking",
            Description: "Disables the Windows location platform policy system-wide.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Advanced,
            Scope: TweakScope.Machine,
            EnabledByDefault: false,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: true,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableLocation", TweakRegistryValueKind.DWord, "1", TweakRevertMode.DeleteValue)
            ]),
        new WindowsTweakDefinition(
            Id: "ClassicContextMenu",
            Name: "Classic Right-Click Context Menu (Win11)",
            Description: "Restores the full classic File Explorer context menu on Windows 11 (build 22000+).",
            Category: "UI",
            RiskLevel: TweakRiskLevel.Advanced,
            Scope: TweakScope.User,
            EnabledByDefault: false,
            MinBuild: 22000,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", TweakRegistryValueKind.String, "", TweakRevertMode.DeleteKeyIfCreated)
            ]),
        new WindowsTweakDefinition(
            Id: "DisableCortana",
            Name: "Disable Cortana Policy",
            Description: "Disables Cortana voice assistant via policy on Pro/Enterprise/Education editions.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Advanced,
            Scope: TweakScope.Machine,
            EnabledByDefault: false,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: ["Pro", "Enterprise", "Education"],
            RequiresAdmin: true,
            RequiresExplorerRestart: false,
            RequiresReboot: true,
            Actions:
            [
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "AllowCortana", TweakRegistryValueKind.DWord, "0", TweakRevertMode.DeleteValue)
            ]),
        new WindowsTweakDefinition(
            Id: "DisableWebSearch",
            Name: "Disable Search Bar Web Connectivity",
            Description: "Blocks Windows Search web queries via policy on Pro/Enterprise/Education editions.",
            Category: "Privacy",
            RiskLevel: TweakRiskLevel.Advanced,
            Scope: TweakScope.Machine,
            EnabledByDefault: false,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: ["Pro", "Enterprise", "Education"],
            RequiresAdmin: true,
            RequiresExplorerRestart: true,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "DisableWebSearch", TweakRegistryValueKind.DWord, "1", TweakRevertMode.DeleteValue),
                new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Windows Search", "ConnectedSearchUseWeb", TweakRegistryValueKind.DWord, "0", TweakRevertMode.DeleteValue)
            ]),
        new WindowsTweakDefinition(
            Id: "DisableGameBar",
            Name: "Disable Xbox Game Bar & DVR",
            Description: "Disables background Game Bar recording and capture overlay for the current user.",
            Category: "Performance",
            RiskLevel: TweakRiskLevel.Advanced,
            Scope: TweakScope.User,
            EnabledByDefault: false,
            MinBuild: 17763,
            MaxBuild: 99999,
            SupportedEditions: [],
            RequiresAdmin: false,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            Actions:
            [
                new(RegistryHiveScope.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1"),
                new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")
            ])
    ]);

    public static IReadOnlyList<WindowsTweakPreset> Presets { get; } = Array.AsReadOnly(
    [
        new WindowsTweakPreset(
            Id: "Developer",
            DisplayName: "Developer",
            Description: "User-scoped productivity defaults: extensions, hidden files, classic Win11 menu, clean search & shutdown.",
            TweakIds: ["ShowFileExtensions", "ShowHiddenFiles", "ClassicContextMenu", "DisableBingSearch", "DisableStartupDelay", "AutoEndHungTasks"]),
        new WindowsTweakPreset(
            Id: "Privacy",
            DisplayName: "Privacy",
            Description: "Policy & user telemetry/advertising/location/search reductions without touching Windows Defender.",
            TweakIds: ["DisableTelemetry", "DisableAdvertisingId", "DisableActivityHistory", "DisableLocationTracking", "DisableCortana", "DisableWebSearch", "DisableBingSearch"]),
        new WindowsTweakPreset(
            Id: "Administration",
            DisplayName: "Administration",
            Description: "IT workstation defaults for visibility, minimized telemetry, and hung-task shutdown.",
            TweakIds: ["ShowFileExtensions", "ShowHiddenFiles", "DisableTelemetry", "DisableBingSearch", "AutoEndHungTasks"]),
        new WindowsTweakPreset(
            Id: "Performance",
            DisplayName: "Performance",
            Description: "Low-impact responsiveness tweaks without disabling Windows Search indexing or hibernation.",
            TweakIds: ["DisableStartupDelay", "AutoEndHungTasks", "DisableGameBar"])
    ]);

    public static WindowsTweakDefinition? FindById(string tweakId)
    {
        if (string.IsNullOrWhiteSpace(tweakId))
            return null;

        return AllTweaks.FirstOrDefault(t => string.Equals(t.Id, tweakId.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
