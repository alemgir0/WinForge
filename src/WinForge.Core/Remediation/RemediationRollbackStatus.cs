namespace WinForge.Core.Remediation;

/// <summary>
/// Status of rollback capability and rollback execution.
/// </summary>
public enum RemediationRollbackStatus
{
    /// <summary>
    /// No backup is available to perform a rollback.
    /// </summary>
    Unavailable = 0,

    /// <summary>
    /// Rollback backup is captured and available to be restored.
    /// </summary>
    Available = 1,

    /// <summary>
    /// Rollback was executed and verified successfully.
    /// </summary>
    Succeeded = 2,

    /// <summary>
    /// Rollback was partially executed or partially verified.
    /// </summary>
    Partial = 3,

    /// <summary>
    /// Rollback execution failed.
    /// </summary>
    Failed = 4
}
