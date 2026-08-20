namespace WinForge.Core.Remediation;

/// <summary>
/// Represents an individual planned change or preservation item within a remediation plan.
/// Action is the authoritative state from which WillChange and ActionLabel are deterministically computed.
/// </summary>
public sealed record RemediationPlanItem
{
    /// <summary>
    /// Configuration layer or scope (e.g., DEVMODE, PrintTicket, Registry, Service).
    /// </summary>
    public required string Layer { get; init; }

    /// <summary>
    /// Name of the setting or attribute being inspected or modified.
    /// </summary>
    public required string SettingName { get; init; }

    /// <summary>
    /// Current detected value of the setting before remediation.
    /// </summary>
    public required string CurrentValue { get; init; }

    /// <summary>
    /// Target value of the setting after remediation.
    /// </summary>
    public required string TargetValue { get; init; }

    /// <summary>
    /// Remediation action to be performed (Preserve, Update, Optional).
    /// Action is authoritative and deterministically drives WillChange and ActionLabel.
    /// </summary>
    public RemediationAction Action { get; init; } = RemediationAction.Preserve;

    /// <summary>
    /// Indicates whether applying this plan item represents a required configuration mutation (true only for Update).
    /// </summary>
    public bool WillChange => Action == RemediationAction.Update;

    /// <summary>
    /// Display label representing the action for presentation/UI binding.
    /// </summary>
    public string ActionLabel => Action switch
    {
        RemediationAction.Update => "Update",
        RemediationAction.Optional => "Optional",
        _ => "Preserve"
    };

    /// <summary>
    /// Informational notes or rationale regarding this configuration item.
    /// </summary>
    public string? Notes { get; init; }
}
