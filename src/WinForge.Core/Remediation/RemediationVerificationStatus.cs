namespace WinForge.Core.Remediation;

/// <summary>
/// Status of post-remediation or post-rollback verification.
/// </summary>
public enum RemediationVerificationStatus
{
    /// <summary>
    /// Verification has not been executed yet.
    /// </summary>
    NotRun = 0,

    /// <summary>
    /// Verification succeeded: all expected target settings match the active state.
    /// </summary>
    Succeeded = 1,

    /// <summary>
    /// Partial verification: some settings were applied or restored, but not all layers reflect expected target state.
    /// </summary>
    Partial = 2,

    /// <summary>
    /// Verification failed: target configuration is not active.
    /// </summary>
    Failed = 3
}
