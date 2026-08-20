using WinForge.Core.Remediation;

namespace WinForge.Core.Tests.Remediation;

public sealed class RemediationModelsTests
{
    [Fact]
    public void RemediationAction_HasExpectedSemanticValues()
    {
        Assert.Equal(0, (int)RemediationAction.Preserve);
        Assert.Equal(1, (int)RemediationAction.Update);
        Assert.Equal(2, (int)RemediationAction.Optional);
    }

    [Fact]
    public void RemediationPlanItem_DefaultActionPreserve_ComputesWillChangeFalseAndActionLabelPreserve()
    {
        var item = new RemediationPlanItem
        {
            Layer = "User Printing Preferences (DEVMODE)",
            SettingName = "DefaultSource",
            CurrentValue = "Tray 1",
            TargetValue = "Tray 1 (Preserved)",
            Action = RemediationAction.Preserve,
            Notes = "Tray preserved"
        };

        Assert.Equal("User Printing Preferences (DEVMODE)", item.Layer);
        Assert.Equal("DefaultSource", item.SettingName);
        Assert.Equal("Tray 1", item.CurrentValue);
        Assert.Equal("Tray 1 (Preserved)", item.TargetValue);
        Assert.Equal(RemediationAction.Preserve, item.Action);
        Assert.False(item.WillChange);
        Assert.Equal("Preserve", item.ActionLabel);
        Assert.Equal("Tray preserved", item.Notes);
    }

    [Fact]
    public void RemediationPlanItem_ActionUpdate_ComputesWillChangeTrueAndActionLabelUpdate()
    {
        var item = new RemediationPlanItem
        {
            Layer = "User Printing Preferences (DEVMODE)",
            SettingName = "Paper Size",
            CurrentValue = "Letter",
            TargetValue = "A4",
            Action = RemediationAction.Update
        };

        Assert.Equal(RemediationAction.Update, item.Action);
        Assert.True(item.WillChange);
        Assert.Equal("Update", item.ActionLabel);
    }

    [Fact]
    public void RemediationPlanItem_ActionOptional_ComputesWillChangeFalseAndActionLabelOptional()
    {
        var item = new RemediationPlanItem
        {
            Layer = "Queue Default PrintTicket",
            SettingName = "PageMediaSize",
            CurrentValue = "NorthAmericaLetter",
            TargetValue = "ISOA4 (Optional / Admin)",
            Action = RemediationAction.Optional,
            Notes = "Opportunistic queue update"
        };

        Assert.Equal(RemediationAction.Optional, item.Action);
        Assert.False(item.WillChange); // False for required-remediation/applicability purposes
        Assert.Equal("Optional", item.ActionLabel);
        Assert.Equal("Opportunistic queue update", item.Notes);
    }

    [Fact]
    public void RemediationVerificationStatus_HasExpectedValues()
    {
        Assert.Equal(0, (int)RemediationVerificationStatus.NotRun);
        Assert.Equal(1, (int)RemediationVerificationStatus.Succeeded);
        Assert.Equal(2, (int)RemediationVerificationStatus.Partial);
        Assert.Equal(3, (int)RemediationVerificationStatus.Failed);
    }

    [Fact]
    public void RemediationRollbackStatus_HasExpectedValues()
    {
        Assert.Equal(0, (int)RemediationRollbackStatus.Unavailable);
        Assert.Equal(1, (int)RemediationRollbackStatus.Available);
        Assert.Equal(2, (int)RemediationRollbackStatus.Succeeded);
        Assert.Equal(3, (int)RemediationRollbackStatus.Partial);
        Assert.Equal(4, (int)RemediationRollbackStatus.Failed);
    }
}
