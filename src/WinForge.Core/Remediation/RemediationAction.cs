namespace WinForge.Core.Remediation;

/// <summary>
/// Specifies the nature of an action to be taken on a configuration setting during remediation.
/// </summary>
public enum RemediationAction
{
    /// <summary>
    /// The setting already matches the desired state or must be preserved as-is.
    /// </summary>
    Preserve = 0,

    /// <summary>
    /// The setting will be updated to the target configuration value.
    /// </summary>
    Update = 1,

    /// <summary>
    /// The setting update is opportunistic/optional (e.g., queue-wide defaults requiring elevated privileges).
    /// </summary>
    Optional = 2
}
