using WinForge.Core.Apps;

namespace WinForge.Modules.Apps;

/// <summary>
/// Read-only security assessment. Actual deployment is blocked until a reviewed, protected
/// staging/launch boundary and authoritative installer recipes are implemented and verified.
/// There is intentionally no Apply method, process runner, elevation, or receipt authorization.
/// </summary>
public sealed class OfflineDeploymentSecurityPreflight(
    OfflinePackageVerificationService packageVerifier,
    ITrustedSignerPolicySecurityInspector policySecurityInspector)
{
    public async Task<OfflineDeploymentSecurityPreflightResult> AnalyzeAsync(
        string packagePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var policySecurity = await policySecurityInspector.InspectPolicySecurityAsync(cancellationToken).ConfigureAwait(false);
        var diagnostics = new List<OfflineInventoryDiagnostic>(policySecurity.Diagnostics);
        OfflinePackageVerificationResult? verification = null;
        if (policySecurity.PassedReadOnlyChecks)
        {
            // Obtain a fresh result from the verifier; never consume a UI-provided receipt as authority.
            verification = await packageVerifier.VerifyPackageAsync(packagePath, cancellationToken).ConfigureAwait(false);
            diagnostics.AddRange(verification.Diagnostics);
            if (verification.OverallStatus != PackageVerificationStatus.TrustedAndIntact ||
                verification.SignatureStatus != ManifestSignatureStatus.ValidTrusted ||
                verification.IntegrityStatus != FileIntegrityStatus.Verified)
                diagnostics.Add(new("DeploymentTrustPrerequisitesFailed", "A locally trusted manifest signature and verified file integrity are mandatory."));
        }

        diagnostics.Add(new("SecureExecutionBoundaryUnavailable",
            "Deployment blocked: protected execution staging and continuous substitution protection have not been established. No installer will run."));
        return new(policySecurity, verification, diagnostics);
    }
}
