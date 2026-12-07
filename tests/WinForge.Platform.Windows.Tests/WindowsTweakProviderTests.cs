using System.Security;
using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;
using WinForge.Platform.Windows.WindowsConfig;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsTweakProviderTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private static WindowsTweakDefinition ClassicContextMenuDef() => new(
        "ClassicContextMenu", "Classic Right-Click Context Menu (Win11)", "Classic menu", "UI",
        TweakRiskLevel.Advanced, TweakScope.User, false, 22000, 99999, [], false, true, false,
        [new(RegistryHiveScope.CurrentUser, @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "", TweakRegistryValueKind.String, "", TweakRevertMode.DeleteKeyIfCreated)]);

    private static WindowsTweakDefinition DisableTelemetryDef() => new(
        "DisableTelemetry", "Disable Diagnostic Telemetry", "Telemetry", "Privacy",
        TweakRiskLevel.Safe, TweakScope.Machine, true, 17763, 99999, ["Pro", "Enterprise", "Education"], true, false, false,
        [new(RegistryHiveScope.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")]);

    private static WindowsTweakDefinition DisableAdvertisingIdDef() => new(
        "DisableAdvertisingId", "Disable Advertising ID", "Ad ID", "Privacy",
        TweakRiskLevel.Safe, TweakScope.User, true, 17763, 99999, [], false, false, false,
        [new(RegistryHiveScope.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", TweakRegistryValueKind.DWord, "0", TweakRevertMode.RestorePrevious, "1")]);

    [Theory]
    [InlineData(@"SOFTWARE\Policies\Microsoft\Windows Defender")]
    [InlineData(@"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection")]
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System")]
    [InlineData(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy")]
    [InlineData(@"SYSTEM\CurrentControlSet\Services\WSearch")]
    [InlineData(@"SOFTWARE\Test\\DoubleSlash")]
    [InlineData(@"SOFTWARE\..\Policies\System")]
    [InlineData(@"SOFTWARE\.\Test")]
    [InlineData(@"\SOFTWARE\LeadingSlash")]
    [InlineData(@"SYSTEM\CurrentControlSet\Control\SecurityProviders\SCHANNEL\Protocols")]
    [InlineData(@"SYSTEM\CurrentControlSet\Control\Lsa")]
    [InlineData(@"SOFTWARE\Microsoft\SystemCertificates\Root")]
    [InlineData(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings\Zones")]
    public void IsForbiddenSecurityKeyPath_BlocksProtectedSecurityAndServicePaths(string path)
    {
        Assert.True(WindowsRegistryStore.IsForbiddenSecurityKeyPath(path));
    }

    [Fact]
    public async Task ClassicContextMenu_EndToEndPlanApplyVerifyAndDeleteKeyIfCreatedRollback_WorksOnWin11()
    {
        var store = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false));
        var provider = new WindowsTweakProvider(store, () => FixedNow);
        var classic = ClassicContextMenuDef();

        var initial = await provider.DetectAsync([classic]);
        var state0 = Assert.Single(initial.Tweaks);
        Assert.Equal(TweakComplianceStatus.NotApplied, state0.ComplianceStatus);
        Assert.True(state0.IsApplicable);

        var plan = await provider.PlanAsync([classic]);
        Assert.True(plan.CanApply);

        var apply = await provider.ApplyAsync(plan, [classic]);
        Assert.True(apply.Succeeded);
        Assert.Equal(RemediationVerificationStatus.Succeeded, apply.VerificationStatus);
        Assert.Equal(TweakComplianceStatus.Applied, Assert.Single(apply.PostApplyStates).ComplianceStatus);
        Assert.True(store.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));

        var rollback = await provider.RollbackAsync(apply.Backups, [classic]);
        Assert.True(rollback.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Succeeded, rollback.RollbackStatus);
        Assert.False(store.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));
    }

    [Fact]
    public async Task EditionAndAdminGating_AndRestorePreviousRollback_EnforcedFailClosed()
    {
        // Home + Non-admin blocks DisableTelemetry (requires Pro/Ent/Edu + Admin).
        var homeStore = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Home", IsAdministrator: false));
        var homeProvider = new WindowsTweakProvider(homeStore, () => FixedNow);
        var telemetry = DisableTelemetryDef();

        var homePlan = await homeProvider.PlanAsync([telemetry]);
        Assert.False(homePlan.CanApply);
        Assert.NotEmpty(homePlan.ValidationErrors);

        // Win10 19045 blocks ClassicContextMenu (requires build 22000+).
        var win10Store = new FakeRegistryStore(new WindowsEnvironmentContext(19045, "Pro", IsAdministrator: true));
        var win10Provider = new WindowsTweakProvider(win10Store, () => FixedNow);
        var classic = ClassicContextMenuDef();
        Assert.Equal(TweakComplianceStatus.Unsupported, Assert.Single((await win10Provider.DetectAsync([classic])).Tweaks).ComplianceStatus);

        // RestorePrevious restores pre-existing DWORD value on DisableAdvertisingId.
        var adTweak = DisableAdvertisingIdDef();
        var adminStore = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: true));
        adminStore.WriteValue(adTweak.Actions[0].Hive, adTweak.Actions[0].KeyPath, adTweak.Actions[0].ValueName, TweakRegistryValueKind.DWord, "1");
        var adminProvider = new WindowsTweakProvider(adminStore, () => FixedNow);

        var adPlan = await adminProvider.PlanAsync([adTweak]);
        var adApply = await adminProvider.ApplyAsync(adPlan, [adTweak]);
        Assert.True(adApply.Succeeded);
        Assert.Equal("0", adminStore.ReadValue(adTweak.Actions[0].Hive, adTweak.Actions[0].KeyPath, adTweak.Actions[0].ValueName, TweakRegistryValueKind.DWord).SerializedValue);

        var adRollback = await adminProvider.RollbackAsync(adApply.Backups, [adTweak]);
        Assert.True(adRollback.Succeeded);
        Assert.Equal("1", adminStore.ReadValue(adTweak.Actions[0].Hive, adTweak.Actions[0].KeyPath, adTweak.Actions[0].ValueName, TweakRegistryValueKind.DWord).SerializedValue);
    }

    private sealed class FakeRegistryStore(
        WindowsEnvironmentContext context,
        Func<string, bool>? failWriteOnValue = null,
        Func<string, bool>? failDeleteOnValue = null,
        Action<string>? onWriteValue = null) : IWindowsRegistryStore
    {
        private readonly Dictionary<(RegistryHiveScope Hive, string Key, string Value), (TweakRegistryValueKind Kind, string? Val)> _values = new();
        private readonly HashSet<(RegistryHiveScope Hive, string Key)> _keys = new();

        public WindowsEnvironmentContext GetEnvironmentContext() => context;

        public bool KeyExists(RegistryHiveScope hive, string keyPath) => _keys.Contains((hive, keyPath.ToUpperInvariant()));

        public RegistryValueSnapshot ReadValue(RegistryHiveScope hive, string keyPath, string valueName, TweakRegistryValueKind expectedKind)
        {
            string normKey = keyPath.ToUpperInvariant();
            bool existsKey = _keys.Contains((hive, normKey));
            if (_values.TryGetValue((hive, normKey, valueName.ToUpperInvariant()), out var entry))
                return new RegistryValueSnapshot(hive, keyPath, valueName, true, true, entry.Val, entry.Kind);

            return new RegistryValueSnapshot(hive, keyPath, valueName, existsKey, false, null, expectedKind);
        }

        public void WriteValue(RegistryHiveScope hive, string keyPath, string valueName, TweakRegistryValueKind kind, string serializedValue)
        {
            if (WindowsRegistryStore.IsForbiddenSecurityKeyPath(keyPath))
                throw new SecurityException("Forbidden test path");
            if (failWriteOnValue?.Invoke(valueName) == true)
                throw new UnauthorizedAccessException($"Simulated write failure on '{valueName}'.");

            string normKey = keyPath.ToUpperInvariant();
            _keys.Add((hive, normKey));
            _values[(hive, normKey, valueName.ToUpperInvariant())] = (kind, serializedValue);
            onWriteValue?.Invoke(valueName);
        }

        public void SeedIncompatibleValue(RegistryHiveScope hive, string keyPath, string valueName, TweakRegistryValueKind kind)
        {
            string normKey = keyPath.ToUpperInvariant();
            _keys.Add((hive, normKey));
            _values[(hive, normKey, valueName.ToUpperInvariant())] = (kind, null);
        }

        public void DeleteValue(RegistryHiveScope hive, string keyPath, string valueName)
        {
            ArgumentNullException.ThrowIfNull(valueName);
            if (failDeleteOnValue?.Invoke(valueName) == true)
                throw new UnauthorizedAccessException($"Simulated delete failure on '{valueName}'.");
            _values.Remove((hive, keyPath.ToUpperInvariant(), valueName.ToUpperInvariant()));
        }

        public void SeedEmptyKey(RegistryHiveScope hive, string keyPath)
        {
            _keys.Add((hive, keyPath.ToUpperInvariant()));
        }

        public void DeleteSubKeyTreeIfCreated(RegistryHiveScope hive, string keyPath)
        {
            string normPrefix = keyPath.ToUpperInvariant();
            _keys.RemoveWhere(k => k.Hive == hive && (k.Key == normPrefix || k.Key.StartsWith(normPrefix + "\\", StringComparison.Ordinal)));
            foreach (var key in _values.Keys.Where(v => v.Hive == hive && (v.Key == normPrefix || v.Key.StartsWith(normPrefix + "\\", StringComparison.Ordinal))).ToArray())
                _values.Remove(key);
        }
    }

    [Fact]
    public async Task ApplyEmptySelection_AndRollbackSnapshotCountMismatch_FailClosed()
    {
        var store = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: true));
        var provider = new WindowsTweakProvider(store, () => FixedNow);

        var forgedEmptyPlan = new WindowsTweakPlan(
            RequestedTweakIds: [],
            Environment: store.GetEnvironmentContext(),
            CanApply: true,
            RequiresElevation: false,
            RequiresExplorerRestart: false,
            RequiresReboot: false,
            ValidationErrors: [],
            PlanItems: [],
            BackupPreviews: [],
            Summary: "Forged empty");

        var applyResult = await provider.ApplyAsync(forgedEmptyPlan, []);
        Assert.False(applyResult.Succeeded);
        Assert.Equal(RemediationVerificationStatus.NotRun, applyResult.VerificationStatus);
        Assert.Contains(applyResult.Diagnostics, d => d.Code == "NoTweaksSelected");

        var adTweak = DisableAdvertisingIdDef();
        var mismatchedBackup = new WindowsTweakBackup(
            adTweak.Id,
            adTweak.Name,
            PreviousSnapshots: [],
            CapturedAtUtc: FixedNow);

        var rollbackResult = await provider.RollbackAsync([mismatchedBackup], [adTweak]);
        Assert.False(rollbackResult.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Failed, rollbackResult.RollbackStatus);
        Assert.Contains(rollbackResult.Diagnostics, d => d.Code == "InvalidBackup");
    }

    [Fact]
    public async Task TrySerializeRegistryValue_MismatchedKindsSafe_AndMultiActionPartialApplyRollback_ReportsPartial()
    {
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue("not-a-number", TweakRegistryValueKind.DWord));
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue("1", TweakRegistryValueKind.DWord));
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue(new byte[] { 1, 2 }, TweakRegistryValueKind.DWord));
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue(new byte[] { 1, 2 }, TweakRegistryValueKind.String));
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue(new[] { "a", "b" }, TweakRegistryValueKind.String));
        Assert.Null(WindowsRegistryStore.TrySerializeRegistryValue(1, TweakRegistryValueKind.String));
        Assert.Equal("hello", WindowsRegistryStore.TrySerializeRegistryValue("hello", TweakRegistryValueKind.String));
        Assert.Equal("1", WindowsRegistryStore.TrySerializeRegistryValue(1, TweakRegistryValueKind.DWord));

        var twoActionTweak = new WindowsTweakDefinition(
            "TwoActionTest", "Two-Action Tweak", "Tests partial state", "Privacy",
            TweakRiskLevel.Safe, TweakScope.User, true, 17763, 99999, [], false, false, false,
            [
                new(RegistryHiveScope.CurrentUser, @"Software\WinForge\TestTwoAction", "ActionOne", TweakRegistryValueKind.DWord, "1", TweakRevertMode.RestorePrevious, "0"),
                new(RegistryHiveScope.CurrentUser, @"Software\WinForge\TestTwoAction", "ActionTwo", TweakRegistryValueKind.DWord, "1", TweakRevertMode.RestorePrevious, "0")
            ]);

        var store = new FakeRegistryStore(
            new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false),
            failWriteOnValue: v => v == "ActionTwo",
            failDeleteOnValue: v => v == "ActionTwo");
        var provider = new WindowsTweakProvider(store, () => FixedNow);

        var plan = await provider.PlanAsync([twoActionTweak]);
        var apply = await provider.ApplyAsync(plan, [twoActionTweak]);
        Assert.False(apply.Succeeded);
        Assert.Equal(RemediationVerificationStatus.Partial, apply.VerificationStatus);
        Assert.Equal(TweakComplianceStatus.PartiallyApplied, Assert.Single(apply.PostApplyStates).ComplianceStatus);

        var rollback = await provider.RollbackAsync(apply.Backups, [twoActionTweak]);
        Assert.False(rollback.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Partial, rollback.RollbackStatus);
    }

    [Fact]
    public async Task NormalizeDeleteValueName_ForwardSlashRejection_ClassicContextMenuExistingKeyRollback_AndApplyDiagnostics()
    {
        Assert.Equal(string.Empty, WindowsRegistryStore.NormalizeDeleteValueName(string.Empty));
        Assert.Equal(string.Empty, WindowsRegistryStore.NormalizeDeleteValueName(null));
        Assert.Equal("Enabled", WindowsRegistryStore.NormalizeDeleteValueName("Enabled"));
        Assert.True(WindowsRegistryStore.IsForbiddenSecurityKeyPath(@"SOFTWARE/Test"));

        var classic = ClassicContextMenuDef();
        var store = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false));
        store.SeedEmptyKey(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath);
        var provider = new WindowsTweakProvider(store, () => FixedNow);

        var plan = await provider.PlanAsync([classic]);
        Assert.True(plan.CanApply);
        var apply = await provider.ApplyAsync(plan, [classic]);
        Assert.True(apply.Succeeded);

        // Rolling back ClassicContextMenu when InprocServer32 existed without a (Default) value deletes "" cleanly.
        var rollback = await provider.RollbackAsync(apply.Backups, [classic]);
        Assert.True(rollback.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Succeeded, rollback.RollbackStatus);
        Assert.False(store.ReadValue(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath, "", TweakRegistryValueKind.String).ValueExists);
        Assert.True(store.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));

        // Direct ApplyAsync with !plan.CanApply surfaces PlanNotApplicable diagnostic.
        var refusedApply = await provider.ApplyAsync(plan with { CanApply = false, Summary = "Blocked directly" }, [classic]);
        Assert.False(refusedApply.Succeeded);
        Assert.Contains(refusedApply.Diagnostics, d => d.Code == "PlanNotApplicable");

        // Direct ApplyAsync with mismatched RequestedTweakIds surfaces PlanSelectionMismatch diagnostic.
        var mismatchedApply = await provider.ApplyAsync(plan with { RequestedTweakIds = ["DifferentId"] }, [classic]);
        Assert.False(mismatchedApply.Succeeded);
        Assert.Contains(mismatchedApply.Diagnostics, d => d.Code == "PlanSelectionMismatch");

        // RollbackCore refuses AccessDenied or metadata-mismatched snapshots with InvalidBackup without deleting state.
        var deniedSnapshotBackup = new WindowsTweakBackup(
            classic.Id,
            classic.Name,
            PreviousSnapshots:
            [
                new RegistryValueSnapshot(
                    classic.Actions[0].Hive,
                    classic.Actions[0].KeyPath,
                    classic.Actions[0].ValueName,
                    KeyExists: false,
                    ValueExists: false,
                    SerializedValue: null,
                    classic.Actions[0].ValueKind,
                    AccessDenied: true)
            ],
            CapturedAtUtc: FixedNow);
        var deniedRollback = await provider.RollbackAsync([deniedSnapshotBackup], [classic]);
        Assert.False(deniedRollback.Succeeded);
        Assert.Contains(deniedRollback.Diagnostics, d => d.Code == "InvalidBackup");
        Assert.True(store.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));

        var wrongTargetBackup = new WindowsTweakBackup(
            classic.Id,
            classic.Name,
            PreviousSnapshots:
            [
                new RegistryValueSnapshot(
                    RegistryHiveScope.CurrentUser,
                    @"Software\Other\Key",
                    classic.Actions[0].ValueName,
                    KeyExists: false,
                    ValueExists: false,
                    SerializedValue: null,
                    classic.Actions[0].ValueKind)
            ],
            CapturedAtUtc: FixedNow);
        var wrongTargetRollback = await provider.RollbackAsync([wrongTargetBackup], [classic]);
        Assert.False(wrongTargetRollback.Succeeded);
        Assert.Contains(wrongTargetRollback.Diagnostics, d => d.Code == "InvalidBackup");
        Assert.True(store.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));
    }

    [Fact]
    public async Task TweakProvider_CancellationPreservesPostWriteBackups_IncompatibleValueBlocked_AndEmptyBackupsRefused()
    {
        var classic = ClassicContextMenuDef();
        var adTweak = DisableAdvertisingIdDef();

        // 1. Pre-mutation cancellation throws OperationCanceledException without touching store.
        var preCancelStore = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false));
        var preCancelProvider = new WindowsTweakProvider(preCancelStore, () => FixedNow);
        var twoPlan = await preCancelProvider.PlanAsync([classic, adTweak]);
        using (var preCts = new CancellationTokenSource())
        {
            preCts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                preCancelProvider.ApplyAsync(twoPlan, [classic, adTweak], preCts.Token));
            Assert.False(preCancelStore.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));
        }

        // 2. Mid-apply cancellation (after tweak 1 write) returns ApplyResult with captured backups for rollback.
        using var midCts = new CancellationTokenSource();
        var midStore = new FakeRegistryStore(
            new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false),
            onWriteValue: _ => midCts.Cancel());
        var midProvider = new WindowsTweakProvider(midStore, () => FixedNow);
        var midApply = await midProvider.ApplyAsync(twoPlan, [classic, adTweak], midCts.Token);
        Assert.False(midApply.Succeeded);
        Assert.Contains(midApply.Diagnostics, d => d.Code == "ApplyCanceled");
        Assert.Single(midApply.Backups);
        Assert.True(midStore.KeyExists(RegistryHiveScope.CurrentUser, classic.Actions[0].KeyPath));
        Assert.False(midStore.KeyExists(RegistryHiveScope.CurrentUser, adTweak.Actions[0].KeyPath));

        // 3. Incompatible existing value type (ValueExists=true, SerializedValue=null) refuses Plan, Apply, and Rollback.
        var incompatStore = new FakeRegistryStore(new WindowsEnvironmentContext(26100, "Pro", IsAdministrator: false));
        incompatStore.SeedIncompatibleValue(adTweak.Actions[0].Hive, adTweak.Actions[0].KeyPath, adTweak.Actions[0].ValueName, TweakRegistryValueKind.DWord);
        var incompatProvider = new WindowsTweakProvider(incompatStore, () => FixedNow);
        var incompatPlan = await incompatProvider.PlanAsync([adTweak]);
        Assert.False(incompatPlan.CanApply);
        Assert.Contains(incompatPlan.ValidationErrors, e => e.Contains("incompatible", StringComparison.OrdinalIgnoreCase));

        var forgedIncompatPlan = incompatPlan with { CanApply = true, ValidationErrors = [] };
        var incompatApply = await incompatProvider.ApplyAsync(forgedIncompatPlan, [adTweak]);
        Assert.False(incompatApply.Succeeded);
        Assert.Contains(incompatApply.Diagnostics, d => d.Code == "IncompatibleRegistryValueType");

        var incompatRollback = await incompatProvider.RollbackAsync(incompatPlan.BackupPreviews, [adTweak]);
        Assert.False(incompatRollback.Succeeded);
        Assert.Contains(incompatRollback.Diagnostics, d => d.Code == "InvalidBackup");

        // 4. Empty backups list passed directly to RollbackAsync fails closed cleanly.
        var emptyRollback = await incompatProvider.RollbackAsync([], [adTweak]);
        Assert.False(emptyRollback.Succeeded);
        Assert.Equal(RemediationRollbackStatus.Unavailable, emptyRollback.RollbackStatus);
        Assert.Contains(emptyRollback.Diagnostics, d => d.Code == "NoBackupsProvided");
    }
}
