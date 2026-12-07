using System.IO;
using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Non-executing M040B deployment dry-run planner.
/// Evaluates trust preflight and approved installer recipes, and unconditionally keeps
/// CanApply => false and IsDeploymentAuthorized => false. Never launches any installer process.
/// </summary>
public sealed class OfflineDeploymentPlanningService
{
    public const string ExecutionDisabledBlocker =
        "Execution disabled: M040A.1 VM acceptance and M040B launch-boundary authorization are required.";

    private readonly OfflineDeploymentSecurityPreflight _preflight;
    private readonly IOfflineDeploymentRecipeRegistry _recipeRegistry;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public OfflineDeploymentPlanningService(
        OfflineDeploymentSecurityPreflight preflight,
        IOfflineDeploymentRecipeRegistry? recipeRegistry = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _preflight = preflight ?? throw new ArgumentNullException(nameof(preflight));
        _recipeRegistry = recipeRegistry ?? new ApprovedInstallerRecipeRegistry();
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public async Task<OfflineDeploymentDryRunPlan> PlanDryRunAsync(
        string packagePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!OfflinePackageVerificationService.TryValidateLocalPackageSourcePath(packagePath, out string fullPackagePath, out string? pathError))
        {
            var invalidDiag = new OfflineInventoryDiagnostic(
                "InvalidPackagePath",
                pathError ?? "Package path is invalid for offline deployment dry-run planning.",
                "packagePath");
            var emptyPolicy = new TrustedSignerPolicySecurityResult(false, [invalidDiag]);
            var emptyPreflight = new OfflineDeploymentSecurityPreflightResult(emptyPolicy, null, [invalidDiag]);
            return new OfflineDeploymentDryRunPlan(
                PackagePath: packagePath ?? "",
                PlannedAtUtc: _utcNowProvider().ToUniversalTime(),
                SecurityPreflight: emptyPreflight,
                Items: [],
                Diagnostics: [invalidDiag],
                ExecutionGateReason: ExecutionDisabledBlocker);
        }

        OfflineDeploymentSecurityPreflightResult preflight =
            await _preflight.AnalyzeAsync(fullPackagePath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var diagnostics = new List<OfflineInventoryDiagnostic>(preflight.Diagnostics);
        var items = new List<OfflineDeploymentDryRunItem>();

        bool isDirectoryPackage = !fullPackagePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                                  Directory.Exists(fullPackagePath);
        if (!isDirectoryPackage)
        {
            diagnostics.Add(new OfflineInventoryDiagnostic(
                "UnsupportedPackageFormatForDeployment",
                "M040B deployment dry-run requires an unpacked package directory (ZIP archives and manifest-only paths are rejected for staging).",
                "packagePath"));
        }

        OfflinePackageVerificationResult? verification = preflight.PackageVerification;
        IReadOnlyList<VerifiedPackageDescriptor> descriptors = verification?.PackageDescriptors ?? [];

        if (descriptors.Count == 0 && verification is not null)
        {
            foreach (VerifiedPackageFileEntry fileEntry in verification.FileResults.Where(f => !f.IsDependency && !f.IsBundledRuntime && !string.IsNullOrWhiteSpace(f.PackageId)))
            {
                descriptors =
                [
                    .. descriptors,
                    new VerifiedPackageDescriptor(
                        fileEntry.PackageId!,
                        fileEntry.PackageId!,
                        PinnedVersion: null,
                        InstallerType: null,
                        PrimaryRelativePath: fileEntry.RelativePath,
                        PrimaryExpectedSha256: fileEntry.ExpectedSha256)
                ];
            }
        }

        foreach (VerifiedPackageDescriptor descriptor in descriptors)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ApprovedInstallerRecipe? recipe = _recipeRegistry.FindApprovedRecipe(
                descriptor.PackageId,
                descriptor.InstallerType);

            VerifiedPackageFileEntry? fileVerification = verification?.FileResults.FirstOrDefault(f =>
                !f.IsDependency &&
                !f.IsBundledRuntime &&
                string.Equals(f.PackageId, descriptor.PackageId, StringComparison.OrdinalIgnoreCase) &&
                (descriptor.PrimaryRelativePath is null ||
                 string.Equals(f.RelativePath, descriptor.PrimaryRelativePath, StringComparison.OrdinalIgnoreCase)));

            bool policyPassed = preflight.PolicySecurity.PassedReadOnlyChecks;
            bool trustSatisfied = preflight.AreTrustPrerequisitesSatisfied;
            bool fileIntegrityVerified = fileVerification is { IsIntegrityVerified: true } &&
                                         verification?.IntegrityStatus == FileIntegrityStatus.Verified;
            bool hasBlockingLimitations = verification?.PackageLimitations.Any(IsBlockingOrOfflineUnsafeLimitation) == true;
            bool hasUnbundledDependency = descriptor.HasUnbundledDependency;
            InstallerAuthenticodeStatus authStatus = fileVerification?.AuthenticodeResult.Status ?? InstallerAuthenticodeStatus.NotEvaluated;
            bool authenticodeVerified = authStatus == InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown;
            bool bundledFilesTrusted = AreBundledFilesVerifiedAndSigned(verification);
            bool singleInstallerFile = descriptor.InstallerFileCount == 1;
            string? resolvedRelPath = descriptor.PrimaryRelativePath ?? fileVerification?.RelativePath;
            bool extensionMatchesRecipe = recipe is not null && DoesExtensionMatchRecipe(resolvedRelPath, recipe.LaunchKind);

            var blockers = new List<string>();
            if (!isDirectoryPackage)
                blockers.Add("Package path is not an unpacked directory package.");
            if (!policyPassed)
                blockers.Add("Local trusted-signer policy security preflight failed.");
            if (!trustSatisfied)
                blockers.Add("Offline package signature trust or integrity prerequisites are not satisfied.");
            if (!fileIntegrityVerified)
                blockers.Add("Primary installer file integrity is not verified.");
            if (!authenticodeVerified)
                blockers.Add($"Primary installer Authenticode signature is not offline-verified ({authStatus}).");
            if (!bundledFilesTrusted)
                blockers.Add("One or more bundled dependency/runtime files failed integrity or Authenticode verification.");
            if (hasUnbundledDependency)
                blockers.Add("Package declares one or more dependencies that are not bundled in the offline package.");
            if (hasBlockingLimitations)
                blockers.Add("Package declares blocking or offline-unsafe readiness limitations.");
            if (!singleInstallerFile)
                blockers.Add($"Package declares {descriptor.InstallerFileCount} installer file(s); M040B requires exactly 1 primary installer file per recipe.");
            if (string.IsNullOrWhiteSpace(descriptor.InstallerType))
                blockers.Add("Manifest does not specify an installerType.");
            else if (recipe is null)
                blockers.Add($"No approved M040B recipe exists for '{descriptor.PackageId}' with installerType '{descriptor.InstallerType}'.");
            else if (!extensionMatchesRecipe)
                blockers.Add($"Primary installer path '{resolvedRelPath ?? "(missing)"}' does not match recipe launch kind '{recipe.LaunchKind}'.");

            blockers.Add(ExecutionDisabledBlocker);

            OfflineDeploymentPlanItemStatus status;
            if (!isDirectoryPackage || !policyPassed || !trustSatisfied || !fileIntegrityVerified || !authenticodeVerified || !bundledFilesTrusted || hasUnbundledDependency)
                status = OfflineDeploymentPlanItemStatus.PackageNotTrusted;
            else if (string.IsNullOrWhiteSpace(descriptor.InstallerType) ||
                     !singleInstallerFile ||
                     hasBlockingLimitations ||
                     (recipe is not null && !extensionMatchesRecipe))
                status = OfflineDeploymentPlanItemStatus.UnsupportedInstallerType;
            else if (recipe is null)
                status = OfflineDeploymentPlanItemStatus.RecipeNotApproved;
            else
                status = OfflineDeploymentPlanItemStatus.EligibleForDryRunOnly;

            ApprovedInstallerRecipe? eligibleRecipe = status == OfflineDeploymentPlanItemStatus.EligibleForDryRunOnly
                ? recipe
                : null;

            string summary = eligibleRecipe is not null
                ? $"Dry-run matched recipe '{eligibleRecipe.LaunchKind}' ({string.Join(' ', eligibleRecipe.QuietArguments)}); execution remains DISABLED."
                : $"Blocked ({status}): {blockers[0]}";

            items.Add(new OfflineDeploymentDryRunItem(
                PackageId: descriptor.PackageId,
                DisplayName: descriptor.PackageName,
                PinnedVersion: descriptor.PinnedVersion,
                InstallerType: descriptor.InstallerType,
                RelativeFilePath: resolvedRelPath,
                ExpectedSha256: descriptor.PrimaryExpectedSha256 ?? fileVerification?.ExpectedSha256,
                MatchedRecipe: eligibleRecipe,
                Status: status,
                WouldRequireElevation: eligibleRecipe?.RequiresElevation ?? true,
                RollbackSupported: eligibleRecipe?.AllowsRollback ?? false,
                Blockers: blockers,
                Summary: summary));
        }

        if (items.Count == 0)
        {
            diagnostics.Add(new OfflineInventoryDiagnostic(
                "NoDeployablePackageEntries",
                "No package installer descriptors were available for dry-run planning (verification or policy prerequisites failed)."));
        }

        return new OfflineDeploymentDryRunPlan(
            PackagePath: packagePath,
            PlannedAtUtc: _utcNowProvider().ToUniversalTime(),
            SecurityPreflight: preflight,
            Items: items,
            Diagnostics: diagnostics,
            ExecutionGateReason: ExecutionDisabledBlocker);
    }

    public Task<OfflineDeploymentExecutionAttemptResult> ExecuteBlockedAsync(
        OfflineDeploymentDryRunPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        cancellationToken.ThrowIfCancellationRequested();

        var diag = new OfflineInventoryDiagnostic(
            "DeploymentExecutionDisabled",
            "M040A.1 real-VM acceptance and M040B launch-boundary sign-off are mandatory before any installer execution can be considered.");

        return Task.FromResult(new OfflineDeploymentExecutionAttemptResult(
            Executed: false,
            IsDeploymentAuthorized: false,
            BlockCode: "DeploymentExecutionDisabled",
            Message: "Offline installer execution is disabled in M040B. Neither dry-run preflight nor verified trust authorizes process launch.",
            Diagnostics: [diag]));
    }

    private static bool IsBlockingOrOfflineUnsafeLimitation(PackageLimitation limitation)
    {
        if (limitation.IsBlocking)
            return true;

        return limitation.Kind is
            PackageLimitationKind.WebBootstrapInstaller or
            PackageLimitationKind.MissingDependencies or
            PackageLimitationKind.MissingInstallerMetadata or
            PackageLimitationKind.WindowsFeatureRequired or
            PackageLimitationKind.StoreLicensingRequired or
            PackageLimitationKind.UnsupportedArchitecture or
            PackageLimitationKind.UnsupportedWindowsVersion or
            PackageLimitationKind.UnsupportedInstallerType or
            PackageLimitationKind.AuthenticationRequired or
            PackageLimitationKind.PackageAgreementsRequired;
    }

    private static bool AreBundledFilesVerifiedAndSigned(OfflinePackageVerificationResult? verification)
    {
        if (verification is null)
            return false;

        foreach (VerifiedPackageFileEntry file in verification.FileResults)
        {
            if (!file.IsDependency && !file.IsBundledRuntime)
                continue;

            if (!file.IsIntegrityVerified)
                return false;

            string normalizedLeaf = Path.GetFileName(file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (string.IsNullOrEmpty(normalizedLeaf) ||
                !string.Equals(normalizedLeaf, file.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (OfflinePackageVerificationService.IsExecutableExtension(normalizedLeaf) &&
                file.AuthenticodeResult.Status != InstallerAuthenticodeStatus.ValidSignatureOfflineRevocationUnknown)
            {
                return false;
            }
        }

        return true;
    }

    private static bool DoesExtensionMatchRecipe(string? relativePath, InstallerLaunchKind launchKind)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        string leaf = Path.GetFileName(relativePath.Replace('/', Path.DirectorySeparatorChar));
        string ext = Path.GetExtension(leaf);
        return launchKind switch
        {
            InstallerLaunchKind.MsiExec => string.Equals(ext, ".msi", StringComparison.OrdinalIgnoreCase),
            InstallerLaunchKind.DirectExecutable => string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }
}
