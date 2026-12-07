using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Read-only registry of approved installer recipes for the five curated WinForge offline packages.
/// All recipes remain execution-disabled (IsExecutionEnabled => false) until M040A.1 VM acceptance
/// and M040B launch-boundary authorization are explicitly granted.
/// </summary>
public sealed class ApprovedInstallerRecipeRegistry : IOfflineDeploymentRecipeRegistry
{
    private static readonly IReadOnlyList<ApprovedInstallerRecipe> Recipes = Array.AsReadOnly(
    [
        new ApprovedInstallerRecipe(
            PackageId: "7zip.7zip",
            DisplayName: "7-Zip",
            ApprovedInstallerType: "msi",
            LaunchKind: InstallerLaunchKind.MsiExec,
            QuietArguments: ["/i", "{installer}", "/qn", "/norestart"],
            ExpectedSuccessExitCodes: [0, 3010],
            RequiresElevation: true,
            AllowsRollback: false,
            SecurityReviewNotes: "Invoke %SystemRoot%\\System32\\msiexec.exe via UseShellExecute=false with protected staging working directory, minimal inherited environment, and DLL search-order hardening; verify msiexec path-reopen risk and M040A.1 + M040B gates before enabling."),
        new ApprovedInstallerRecipe(
            PackageId: "VideoLAN.VLC",
            DisplayName: "VLC media player",
            ApprovedInstallerType: "nullsoft",
            LaunchKind: InstallerLaunchKind.DirectExecutable,
            QuietArguments: ["/S"],
            ExpectedSuccessExitCodes: [0],
            RequiresElevation: true,
            AllowsRollback: false,
            SecurityReviewNotes: "NSIS silent install (/S); review vendor child-process extraction, DLL side-loading vectors in protected working directory, and Authenticode/SHA-256 revalidation under M040B before enabling."),
        new ApprovedInstallerRecipe(
            PackageId: "Notepad++.Notepad++",
            DisplayName: "Notepad++",
            ApprovedInstallerType: "nullsoft",
            LaunchKind: InstallerLaunchKind.DirectExecutable,
            QuietArguments: ["/S"],
            ExpectedSuccessExitCodes: [0],
            RequiresElevation: true,
            AllowsRollback: false,
            SecurityReviewNotes: "NSIS silent install (/S); verify protected temp/staging directory isolation, minimal inherited environment, and M040A.1 + M040B launch-boundary sign-off before enabling."),
        new ApprovedInstallerRecipe(
            PackageId: "Mozilla.Firefox",
            DisplayName: "Mozilla Firefox",
            ApprovedInstallerType: "msi",
            LaunchKind: InstallerLaunchKind.MsiExec,
            QuietArguments: ["/i", "{installer}", "/qn", "/norestart"],
            ExpectedSuccessExitCodes: [0, 3010],
            RequiresElevation: true,
            AllowsRollback: false,
            SecurityReviewNotes: "Invoke %SystemRoot%\\System32\\msiexec.exe with UseShellExecute=false, minimal inherited environment, and protected staging; requires M040A.1 + M040B launch-boundary sign-off before enabling."),
        new ApprovedInstallerRecipe(
            PackageId: "Git.Git",
            DisplayName: "Git for Windows",
            ApprovedInstallerType: "inno",
            LaunchKind: InstallerLaunchKind.DirectExecutable,
            QuietArguments: ["/VERYSILENT", "/NORESTART", "/SP-"],
            ExpectedSuccessExitCodes: [0, 3010],
            RequiresElevation: true,
            AllowsRollback: false,
            SecurityReviewNotes: "Inno Setup silent flags; review custom child/script extraction, PATH/environment hygiene, and M040A.1 + M040B launch-boundary sign-off before enabling.")
    ]);

    public IReadOnlyList<ApprovedInstallerRecipe> GetAllRecipes() => Recipes;

    public ApprovedInstallerRecipe? FindApprovedRecipe(string packageId, string? installerType)
    {
        if (string.IsNullOrWhiteSpace(packageId) || string.IsNullOrWhiteSpace(installerType))
            return null;

        string normalizedId = packageId.Trim();
        string normalizedType = installerType.Trim();

        return Recipes.FirstOrDefault(r =>
            string.Equals(r.PackageId, normalizedId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.ApprovedInstallerType, normalizedType, StringComparison.OrdinalIgnoreCase));
    }
}
