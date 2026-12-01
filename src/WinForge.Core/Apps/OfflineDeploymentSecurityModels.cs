namespace WinForge.Core.Apps;

/// <summary>
/// A read-only ACL snapshot, not a lock, policy-content validation, or execution capability.
/// Even a passing snapshot must never authorize an installer.
/// </summary>
public sealed record TrustedSignerPolicySecurityResult(
    bool PassedReadOnlyChecks,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics);

public interface ITrustedSignerPolicySecurityInspector
{
    Task<TrustedSignerPolicySecurityResult> InspectPolicySecurityAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Milestone 040 stops at the security preflight. No secure execution staging boundary exists yet.
/// Neither a trusted verification receipt nor a passing ACL snapshot grants deployment authority.
/// </summary>
public sealed record OfflineDeploymentSecurityPreflightResult(
    TrustedSignerPolicySecurityResult PolicySecurity,
    OfflinePackageVerificationResult? PackageVerification,
    IReadOnlyList<OfflineInventoryDiagnostic> Diagnostics)
{
    public bool AreTrustPrerequisitesSatisfied =>
        PolicySecurity.PassedReadOnlyChecks &&
        PackageVerification is
        {
            OverallStatus: PackageVerificationStatus.TrustedAndIntact,
            SignatureStatus: ManifestSignatureStatus.ValidTrusted,
            IntegrityStatus: FileIntegrityStatus.Verified
        };

    public bool IsDeploymentAuthorized => false;
}
