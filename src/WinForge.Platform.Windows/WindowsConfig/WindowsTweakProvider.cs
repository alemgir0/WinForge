using System.Globalization;
using System.Security;
using WinForge.Core.Remediation;
using WinForge.Core.WindowsConfig;

namespace WinForge.Platform.Windows.WindowsConfig;

public sealed class WindowsTweakProvider : IWindowsTweakProvider
{
    private readonly IWindowsRegistryStore _store;
    private readonly Func<DateTimeOffset> _utcNowProvider;

    public WindowsTweakProvider()
        : this(new WindowsRegistryStore(), () => DateTimeOffset.UtcNow)
    {
    }

    internal WindowsTweakProvider(
        IWindowsRegistryStore store,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public Task<WindowsTweakDetectionResult> DetectAsync(
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Task.Run(() => DetectCore(catalog, cancellationToken), cancellationToken);
    }

    public Task<WindowsTweakPlan> PlanAsync(
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedTweaks);
        return Task.Run(() => PlanCore(selectedTweaks, cancellationToken), cancellationToken);
    }

    public Task<WindowsTweakApplyResult> ApplyAsync(
        WindowsTweakPlan plan,
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(selectedTweaks);
        return Task.Run(() => ApplyCore(plan, selectedTweaks, cancellationToken), cancellationToken);
    }

    public Task<WindowsTweakRollbackResult> RollbackAsync(
        IReadOnlyList<WindowsTweakBackup> backups,
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backups);
        ArgumentNullException.ThrowIfNull(catalog);
        return Task.Run(() => RollbackCore(backups, catalog, cancellationToken), cancellationToken);
    }

    private WindowsTweakDetectionResult DetectCore(
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        WindowsEnvironmentContext env = _store.GetEnvironmentContext();
        var states = new List<TweakDetectionState>(catalog.Count);
        var diagnostics = new List<WindowsConfigDiagnostic>();
        bool isPartial = false;

        foreach (WindowsTweakDefinition def in catalog)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TweakDetectionState state = InspectTweakState(def, env);
            states.Add(state);
            if (state.ComplianceStatus == TweakComplianceStatus.AccessDenied)
            {
                isPartial = true;
                diagnostics.Add(new("RegistryAccessDenied", $"Access denied inspecting '{def.Id}'.", def.Id));
            }
        }

        return new WindowsTweakDetectionResult(env, states, isPartial, diagnostics, _utcNowProvider());
    }

    private WindowsTweakPlan PlanCore(
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        WindowsEnvironmentContext env = _store.GetEnvironmentContext();
        var validationErrors = new List<string>();
        var items = new List<RemediationPlanItem>();
        var backupPreviews = new List<WindowsTweakBackup>();
        DateTimeOffset now = _utcNowProvider();

        foreach (WindowsTweakDefinition def in selectedTweaks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            (bool applicable, string? reason) = EvaluateApplicability(def, env);
            if (!applicable)
                validationErrors.Add($"'{def.Name}': {reason}");

            var prevSnapshots = new List<RegistryValueSnapshot>(def.Actions.Count);
            foreach (TweakRegistryAction action in def.Actions)
            {
                RegistryValueSnapshot snap = _store.ReadValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind);
                prevSnapshots.Add(snap);
                if (snap.AccessDenied)
                    validationErrors.Add($"'{def.Name}': Access denied reading '{action.KeyPath}'.");
                else if (snap.ValueExists && snap.SerializedValue is null)
                    validationErrors.Add($"'{def.Name}': Existing value at '{action.KeyPath}\\{action.ValueName}' has an incompatible registry value type and cannot be safely backed up.");

                string currentLabel = snap.AccessDenied
                    ? "(access denied)"
                    : snap.ValueExists
                        ? (snap.SerializedValue ?? "(incompatible type)")
                        : "(not set)";
                bool matchesTarget = !snap.AccessDenied && snap.ValueExists && snap.SerializedValue is not null &&
                    string.Equals(snap.SerializedValue, action.DesiredSerializedValue, StringComparison.Ordinal);

                items.Add(new RemediationPlanItem
                {
                    Layer = $"{action.Hive}\\{action.KeyPath}",
                    SettingName = $"{def.Id}: {(string.IsNullOrEmpty(action.ValueName) ? "(Default)" : action.ValueName)}",
                    CurrentValue = currentLabel,
                    TargetValue = action.DesiredSerializedValue,
                    Action = matchesTarget ? RemediationAction.Preserve : RemediationAction.Update
                });
            }

            backupPreviews.Add(new WindowsTweakBackup(def.Id, def.Name, prevSnapshots, now));
        }

        bool canApply = validationErrors.Count == 0 && selectedTweaks.Count > 0;
        bool requiresElevation = selectedTweaks.Any(t => t.RequiresAdmin);
        string summary = canApply
            ? $"Ready to apply {selectedTweaks.Count} tweak(s) ({items.Count(i => i.WillChange)} registry update(s))."
            : string.Join(" ", validationErrors.Distinct(StringComparer.Ordinal));

        return new WindowsTweakPlan(
            RequestedTweakIds: selectedTweaks.Select(t => t.Id).ToArray(),
            Environment: env,
            CanApply: canApply,
            RequiresElevation: requiresElevation,
            RequiresExplorerRestart: selectedTweaks.Any(t => t.RequiresExplorerRestart),
            RequiresReboot: selectedTweaks.Any(t => t.RequiresReboot),
            ValidationErrors: validationErrors.Distinct(StringComparer.Ordinal).ToArray(),
            PlanItems: items,
            BackupPreviews: backupPreviews,
            Summary: summary);
    }

    private WindowsTweakApplyResult ApplyCore(
        WindowsTweakPlan plan,
        IReadOnlyList<WindowsTweakDefinition> selectedTweaks,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        WindowsEnvironmentContext env = _store.GetEnvironmentContext();
        var diagnostics = new List<WindowsConfigDiagnostic>();

        if (selectedTweaks.Count == 0)
        {
            diagnostics.Add(new("NoTweaksSelected", "At least one Windows tweak must be selected for application."));
        }
        else if (!plan.RequestedTweakIds
                     .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                     .SequenceEqual(selectedTweaks.Select(t => t.Id).OrderBy(id => id, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase))
        {
            diagnostics.Add(new("PlanSelectionMismatch", "Selected tweaks do not match the planned tweak IDs."));
        }

        foreach (WindowsTweakDefinition def in selectedTweaks)
        {
            (bool applicable, string? reason) = EvaluateApplicability(def, env);
            if (!applicable)
            {
                diagnostics.Add(new("InapplicableTweak", $"Tweak '{def.Id}' is not applicable: {reason}", def.Id));
            }
        }

        if (!plan.CanApply || plan.ValidationErrors.Count > 0 || diagnostics.Count > 0)
        {
            string reason = diagnostics.FirstOrDefault()?.Message ?? plan.Summary;
            if (diagnostics.Count == 0)
            {
                diagnostics.Add(new("PlanNotApplicable", reason));
            }

            return new WindowsTweakApplyResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                Backups: [],
                PostApplyStates: [],
                Diagnostics: diagnostics,
                Summary: $"Windows tweak apply refused: {reason}",
                CompletedAtUtc: _utcNowProvider());
        }

        DateTimeOffset now = _utcNowProvider();
        var capturedBackups = new List<WindowsTweakBackup>(selectedTweaks.Count);
        bool anyWriteError = false;
        bool anyWriteAttempted = false;
        bool canceledAfterWrite = false;

        foreach (WindowsTweakDefinition def in selectedTweaks)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                if (!anyWriteAttempted)
                    cancellationToken.ThrowIfCancellationRequested();

                anyWriteError = true;
                diagnostics.Add(new("ApplyCanceled", "Apply was canceled after registry mutations began; backups were preserved for rollback.", def.Id));
                break;
            }

            var prevSnapshots = def.Actions
                .Select(a => _store.ReadValue(a.Hive, a.KeyPath, a.ValueName, a.ValueKind))
                .ToArray();

            if (prevSnapshots.Any(s => s.AccessDenied))
            {
                anyWriteError = true;
                diagnostics.Add(new("BackupReadDenied", $"Cannot snapshot pre-change registry state for '{def.Id}'.", def.Id));
                continue;
            }

            if (prevSnapshots.Any(s => s.ValueExists && s.SerializedValue is null))
            {
                anyWriteError = true;
                diagnostics.Add(new("IncompatibleRegistryValueType", $"Existing registry value for '{def.Id}' has an incompatible value type and cannot be safely backed up.", def.Id));
                continue;
            }

            capturedBackups.Add(new WindowsTweakBackup(def.Id, def.Name, prevSnapshots, now));

            foreach (TweakRegistryAction action in def.Actions)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    if (!anyWriteAttempted)
                        cancellationToken.ThrowIfCancellationRequested();

                    anyWriteError = true;
                    canceledAfterWrite = true;
                    diagnostics.Add(new("ApplyCanceled", "Apply was canceled mid-tweak after registry mutations began; backups were preserved for rollback.", def.Id));
                    break;
                }

                anyWriteAttempted = true;
                try
                {
                    _store.WriteValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind, action.DesiredSerializedValue);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or System.IO.IOException)
                {
                    anyWriteError = true;
                    diagnostics.Add(new("RegistryWriteFailed", $"Failed writing '{action.KeyPath}\\{action.ValueName}': {ex.Message}", def.Id, ex.HResult));
                }
            }

            if (canceledAfterWrite)
                break;
        }

        var postStates = selectedTweaks.Select(d => InspectTweakState(d, env)).ToArray();
        int appliedCount = postStates.Count(s => s.ComplianceStatus == TweakComplianceStatus.Applied);
        int partialOrAppliedCount = postStates.Count(s =>
            s.ComplianceStatus is TweakComplianceStatus.Applied or TweakComplianceStatus.PartiallyApplied);

        RemediationVerificationStatus verification = (appliedCount == selectedTweaks.Count && !anyWriteError)
            ? RemediationVerificationStatus.Succeeded
            : partialOrAppliedCount > 0
                ? RemediationVerificationStatus.Partial
                : RemediationVerificationStatus.Failed;

        bool succeeded = verification == RemediationVerificationStatus.Succeeded;
        return new WindowsTweakApplyResult(
            Succeeded: succeeded,
            VerificationStatus: verification,
            Backups: capturedBackups,
            PostApplyStates: postStates,
            Diagnostics: diagnostics,
            Summary: $"Applied {appliedCount}/{selectedTweaks.Count} tweak(s); verification = {verification}.",
            CompletedAtUtc: _utcNowProvider());
    }

    private WindowsTweakRollbackResult RollbackCore(
        IReadOnlyList<WindowsTweakBackup> backups,
        IReadOnlyList<WindowsTweakDefinition> catalog,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (backups.Count == 0)
        {
            return new WindowsTweakRollbackResult(
                Succeeded: false,
                VerificationStatus: RemediationVerificationStatus.NotRun,
                RollbackStatus: RemediationRollbackStatus.Unavailable,
                PostRollbackStates: [],
                Diagnostics: [new("NoBackupsProvided", "No tweak backups were provided for rollback.")],
                Summary: "Windows tweak rollback refused: no backups provided.",
                CompletedAtUtc: _utcNowProvider());
        }

        WindowsEnvironmentContext env = _store.GetEnvironmentContext();
        var diagnostics = new List<WindowsConfigDiagnostic>();
        var restoredDefs = new List<WindowsTweakDefinition>();
        int succeededActions = 0;
        bool anyError = false;

        foreach (WindowsTweakBackup backup in backups)
        {
            cancellationToken.ThrowIfCancellationRequested();

            WindowsTweakDefinition? def = catalog.FirstOrDefault(c => string.Equals(c.Id, backup.TweakId, StringComparison.OrdinalIgnoreCase));
            if (def is null)
            {
                anyError = true;
                diagnostics.Add(new("UnknownBackupTweak", $"Catalog definition missing for tweak '{backup.TweakId}'.", backup.TweakId));
                continue;
            }

            if (def.RequiresAdmin && !env.IsAdministrator)
            {
                anyError = true;
                diagnostics.Add(new("ElevationRequired", $"Administrator privileges are required to roll back '{def.Id}'.", def.Id));
                continue;
            }

            if (backup.PreviousSnapshots.Count != def.Actions.Count)
            {
                anyError = true;
                diagnostics.Add(new(
                    "InvalidBackup",
                    $"Backup snapshot count ({backup.PreviousSnapshots.Count}) does not match action count ({def.Actions.Count}) for tweak '{def.Id}'.",
                    def.Id));
                continue;
            }

            bool snapshotInvalid = false;
            for (int idx = 0; idx < def.Actions.Count; idx++)
            {
                TweakRegistryAction action = def.Actions[idx];
                RegistryValueSnapshot snapshot = backup.PreviousSnapshots[idx];
                if (snapshot.AccessDenied ||
                    snapshot.ValueKind != action.ValueKind ||
                    (snapshot.ValueExists && snapshot.SerializedValue is null) ||
                    (snapshot.ValueExists &&
                     snapshot.ValueKind == TweakRegistryValueKind.DWord &&
                     !int.TryParse(snapshot.SerializedValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) ||
                    snapshot.Hive != action.Hive ||
                    !string.Equals(snapshot.KeyPath, action.KeyPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(snapshot.ValueName, action.ValueName, StringComparison.OrdinalIgnoreCase))
                {
                    anyError = true;
                    diagnostics.Add(new(
                        "InvalidBackup",
                        $"Backup snapshot {idx} for tweak '{def.Id}' is denied, incompatible, or does not match catalog action '{action.KeyPath}\\{action.ValueName}'.",
                        def.Id));
                    snapshotInvalid = true;
                    break;
                }
            }

            if (snapshotInvalid)
                continue;

            restoredDefs.Add(def);

            for (int idx = 0; idx < def.Actions.Count; idx++)
            {
                TweakRegistryAction action = def.Actions[idx];
                RegistryValueSnapshot snapshot = backup.PreviousSnapshots[idx];

                try
                {
                    RestoreSnapshot(action, snapshot);
                    succeededActions++;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or System.IO.IOException)
                {
                    anyError = true;
                    diagnostics.Add(new("RegistryRollbackFailed", $"Rollback failed on '{action.KeyPath}': {ex.Message}", def.Id, ex.HResult));
                }
            }
        }

        var postStates = restoredDefs.Select(d => InspectTweakState(d, env)).ToArray();
        RemediationVerificationStatus verification = !anyError && restoredDefs.Count == backups.Count
            ? RemediationVerificationStatus.Succeeded
            : succeededActions > 0
                ? RemediationVerificationStatus.Partial
                : RemediationVerificationStatus.Failed;

        RemediationRollbackStatus rollbackStatus = verification switch
        {
            RemediationVerificationStatus.Succeeded => RemediationRollbackStatus.Succeeded,
            RemediationVerificationStatus.Partial => RemediationRollbackStatus.Partial,
            _ => RemediationRollbackStatus.Failed
        };

        return new WindowsTweakRollbackResult(
            Succeeded: rollbackStatus == RemediationRollbackStatus.Succeeded,
            VerificationStatus: verification,
            RollbackStatus: rollbackStatus,
            PostRollbackStates: postStates,
            Diagnostics: diagnostics,
            Summary: $"Windows tweak rollback finished with status {rollbackStatus}.",
            CompletedAtUtc: _utcNowProvider());
    }

    private void RestoreSnapshot(TweakRegistryAction action, RegistryValueSnapshot snapshot)
    {
        switch (action.RevertMode)
        {
            case TweakRevertMode.RestorePrevious:
                if (snapshot.ValueExists && snapshot.SerializedValue is not null)
                    _store.WriteValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind, snapshot.SerializedValue);
                else
                    _store.DeleteValue(action.Hive, action.KeyPath, action.ValueName);
                break;

            case TweakRevertMode.UseDefaultValue:
                if (action.DefaultSerializedValue is not null)
                    _store.WriteValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind, action.DefaultSerializedValue);
                else
                    _store.DeleteValue(action.Hive, action.KeyPath, action.ValueName);
                break;

            case TweakRevertMode.DeleteValue:
                _store.DeleteValue(action.Hive, action.KeyPath, action.ValueName);
                break;

            case TweakRevertMode.DeleteKeyIfCreated:
                if (!snapshot.KeyExists)
                    _store.DeleteSubKeyTreeIfCreated(action.Hive, action.KeyPath);
                else if (snapshot.ValueExists && snapshot.SerializedValue is not null)
                    _store.WriteValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind, snapshot.SerializedValue);
                else
                    _store.DeleteValue(action.Hive, action.KeyPath, action.ValueName);
                break;
        }
    }

    private TweakDetectionState InspectTweakState(WindowsTweakDefinition def, WindowsEnvironmentContext env)
    {
        (bool applicable, string? reason) = EvaluateApplicability(def, env);
        var snapshots = new List<RegistryValueSnapshot>(def.Actions.Count);
        int matched = 0;
        bool accessDenied = false;

        foreach (TweakRegistryAction action in def.Actions)
        {
            RegistryValueSnapshot snap = _store.ReadValue(action.Hive, action.KeyPath, action.ValueName, action.ValueKind);
            snapshots.Add(snap);
            if (snap.AccessDenied)
                accessDenied = true;
            else if (snap.ValueExists && string.Equals(snap.SerializedValue, action.DesiredSerializedValue, StringComparison.Ordinal))
                matched++;
        }

        TweakComplianceStatus status;
        if (accessDenied)
            status = TweakComplianceStatus.AccessDenied;
        else if (!applicable && !def.RequiresAdmin)
            status = TweakComplianceStatus.Unsupported;
        else if (!applicable && def.RequiresAdmin && (env.OsBuild < def.MinBuild || env.OsBuild > def.MaxBuild))
            status = TweakComplianceStatus.Unsupported;
        else if (def.SupportedEditions.Count > 0 &&
                 !def.SupportedEditions.Contains(env.OsEdition, StringComparer.OrdinalIgnoreCase))
            status = TweakComplianceStatus.Unsupported;
        else if (matched == def.Actions.Count)
            status = TweakComplianceStatus.Applied;
        else if (matched == 0)
            status = TweakComplianceStatus.NotApplied;
        else
            status = TweakComplianceStatus.PartiallyApplied;

        return new TweakDetectionState(def, status, applicable, reason, snapshots);
    }

    private static (bool Applicable, string? Reason) EvaluateApplicability(
        WindowsTweakDefinition def,
        WindowsEnvironmentContext env)
    {
        if (env.OsBuild < def.MinBuild || env.OsBuild > def.MaxBuild)
            return (false, $"Requires Windows build {def.MinBuild}-{def.MaxBuild} (current build: {env.OsBuild}).");

        if (def.SupportedEditions.Count > 0 &&
            !def.SupportedEditions.Contains(env.OsEdition, StringComparer.OrdinalIgnoreCase))
        {
            return (false, $"Supported on editions [{string.Join(", ", def.SupportedEditions)}] (current: {env.OsEdition}).");
        }

        if (def.RequiresAdmin && !env.IsAdministrator)
            return (false, "Administrator privileges required (no auto-elevation).");

        return (true, null);
    }
}
