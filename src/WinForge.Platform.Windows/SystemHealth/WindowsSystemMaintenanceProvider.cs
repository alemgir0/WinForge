using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32.SafeHandles;
using WinForge.Core.Security;
using WinForge.Core.SystemHealth;
using WinForge.Platform.Windows.Security;

namespace WinForge.Platform.Windows.SystemHealth;

public sealed class WindowsSystemMaintenanceProvider : ISystemMaintenanceProvider
{
    internal const int MaxScanEntries = 50_000;
    internal const int MaxAllowedAgeDays = 3650;
    private const int MaxTraversalDepth = 64;
    private static readonly TimeSpan IntegrityCheckTimeout = TimeSpan.FromMinutes(2);

    private readonly string _userTempPath;
    private readonly string _systemTempPath;
    private readonly Func<DateTimeOffset> _utcNowProvider;
    private readonly Func<bool> _isAdminProvider;
    private readonly int _maxScanEntries;

    public WindowsSystemMaintenanceProvider()
        : this(
            Path.GetTempPath(),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"),
            () => DateTimeOffset.UtcNow,
            WindowsPrivilegeProbe.IsCurrentProcessAdministrator)
    {
    }

    internal WindowsSystemMaintenanceProvider(
        string userTempPath,
        string systemTempPath,
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<bool>? isAdminProvider = null,
        int maxScanEntries = MaxScanEntries)
    {
        _userTempPath = userTempPath ?? "";
        _systemTempPath = systemTempPath ?? "";
        _utcNowProvider = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        _isAdminProvider = isAdminProvider ?? WindowsPrivilegeProbe.IsCurrentProcessAdministrator;
        _maxScanEntries = Math.Max(1, maxScanEntries);
    }

    public Task<TempCleanupPlan> PlanTempCleanupAsync(
        TempCleanupPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(() => PlanTempCleanupCore(request, cancellationToken), cancellationToken);
    }

    public Task<TempCleanupResult> ExecuteTempCleanupAsync(
        TempCleanupPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return Task.Run(() => ExecuteTempCleanupCore(plan, cancellationToken), cancellationToken);
    }

    public async Task<SystemIntegrityCheckResult> RunReadOnlyIntegrityCheckAsync(
        SystemIntegrityCheckKind kind,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!Enum.IsDefined(kind))
        {
            return new SystemIntegrityCheckResult(
                kind, false, false, false, null,
                $"Unsupported integrity check '{kind}'.", null,
                [new SystemInventoryDiagnostic("InvalidCheckKind", $"Unsupported integrity check '{kind}'.")],
                _utcNowProvider());
        }

        if (!_isAdminProvider())
        {
            return new SystemIntegrityCheckResult(
                Kind: kind,
                Executed: false,
                Succeeded: false,
                RequiresElevation: true,
                NativeExitCode: null,
                Summary: "Read-only system integrity check requires Administrator privileges (auto-elevation is disabled).",
                OutputExcerpt: null,
                Diagnostics: [new SystemInventoryDiagnostic("ElevationRequired", "Administrator privileges are required for SFC / DISM read-only checks.")],
                CompletedAtUtc: _utcNowProvider());
        }

        string sys32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        (string exePath, string[] args) = kind switch
        {
            SystemIntegrityCheckKind.SfcVerifyOnly => (Path.Combine(sys32, "sfc.exe"), new[] { "/verifyonly" }),
            SystemIntegrityCheckKind.DismCheckHealth => (Path.Combine(sys32, "DISM.exe"), new[] { "/Online", "/Cleanup-Image", "/CheckHealth" }),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Environment.SystemDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (string arg in args)
            startInfo.ArgumentList.Add(arg);

        try
        {
            using var proc = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"Failed to start '{exePath}'.");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(IntegrityCheckTimeout);

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                string stdout = await stdoutTask.ConfigureAwait(false);
                string stderr = await stderrTask.ConfigureAwait(false);
                string combined = CombineOutput(stdout, stderr);
                string excerpt = combined.Length > 1200 ? combined[^1200..] : combined;
                bool ok = proc.ExitCode == 0;

                return new SystemIntegrityCheckResult(
                    Kind: kind,
                    Executed: true,
                    Succeeded: ok,
                    RequiresElevation: false,
                    NativeExitCode: proc.ExitCode,
                    Summary: ok
                        ? $"{kind} completed cleanly (exit 0)."
                        : $"{kind} exited with code {proc.ExitCode}.",
                    OutputExcerpt: string.IsNullOrWhiteSpace(excerpt) ? null : excerpt,
                    Diagnostics: ok ? [] : [new SystemInventoryDiagnostic("IntegrityCheckNonZero", $"{Path.GetFileName(exePath)} exited with code {proc.ExitCode}.", exePath, proc.ExitCode)],
                    CompletedAtUtc: _utcNowProvider());
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort process cleanup.
                }

                try
                {
                    await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
                }
                catch
                {
                    // Observe reader tasks to avoid unobserved task exceptions after process kill.
                }

                if (cancellationToken.IsCancellationRequested)
                    throw;

                return new SystemIntegrityCheckResult(
                    Kind: kind,
                    Executed: true,
                    Succeeded: false,
                    RequiresElevation: false,
                    NativeExitCode: -1,
                    Summary: $"{kind} timed out after {(int)IntegrityCheckTimeout.TotalSeconds}s.",
                    OutputExcerpt: null,
                    Diagnostics: [new SystemInventoryDiagnostic("IntegrityCheckTimeout", "Read-only integrity check timed out.")],
                    CompletedAtUtc: _utcNowProvider());
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new SystemIntegrityCheckResult(
                Kind: kind,
                Executed: false,
                Succeeded: false,
                RequiresElevation: false,
                NativeExitCode: null,
                Summary: $"Failed to run {kind}: {ex.Message}",
                OutputExcerpt: null,
                Diagnostics: [new SystemInventoryDiagnostic("ProcessLaunchFailed", ex.Message, exePath, ex.HResult)],
                CompletedAtUtc: _utcNowProvider());
        }
    }

    private TempCleanupPlan PlanTempCleanupCore(TempCleanupPlanRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset now = _utcNowProvider().ToUniversalTime();
        var validationErrors = new List<string>();
        if (!Enum.IsDefined(request.Scope))
            validationErrors.Add($"Unsupported cleanup scope '{request.Scope}'.");
        if (request.MinimumAgeDays is < 1 or > MaxAllowedAgeDays)
            validationErrors.Add($"MinimumAgeDays must be between 1 and {MaxAllowedAgeDays} days.");

        DateTimeOffset cutoffUtc = request.MinimumAgeDays is >= 1 and <= MaxAllowedAgeDays
            ? now.AddDays(-request.MinimumAgeDays)
            : now;
        bool isAdmin = _isAdminProvider();

        IReadOnlyList<(string Label, string RawPath, bool RequiresAdmin)> rawTargets = SelectTargets(request.Scope);
        var previews = new List<TempCleanupTargetPreview>(rawTargets.Count);
        int remainingBudget = _maxScanEntries;

        foreach ((string label, string rawPath, bool requiresAdmin) in rawTargets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(rawPath))
            {
                previews.Add(new TempCleanupTargetPreview(label, "", false, false, requiresAdmin && !isAdmin, 0, 0, 0, "Directory path is not configured."));
                continue;
            }

            string fullRoot;
            try
            {
                fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath));
            }
            catch (Exception ex)
            {
                previews.Add(new TempCleanupTargetPreview(label, rawPath, false, false, requiresAdmin && !isAdmin, 0, 0, 0, ex.Message));
                continue;
            }

            if (IsUnsafeCleanupRoot(fullRoot))
            {
                previews.Add(new TempCleanupTargetPreview(
                    label,
                    fullRoot,
                    DirectoryExists: Directory.Exists(fullRoot),
                    IsAccessible: false,
                    RequiresElevation: requiresAdmin && !isAdmin,
                    EligibleFileCount: 0,
                    EligibleBytes: 0,
                    SkippedReparseOrLockedCount: 0,
                    DiagnosticMessage: "Cleanup target points to a protected drive, OS, or profile root and was refused."));
                continue;
            }

            if (requiresAdmin && !isAdmin)
            {
                previews.Add(new TempCleanupTargetPreview(
                    label,
                    fullRoot,
                    DirectoryExists: Directory.Exists(fullRoot),
                    IsAccessible: false,
                    RequiresElevation: true,
                    EligibleFileCount: 0,
                    EligibleBytes: 0,
                    SkippedReparseOrLockedCount: 0,
                    DiagnosticMessage: "Administrator privileges are required to clean System Temp (auto-elevation is disabled)."));
                continue;
            }

            if (!Directory.Exists(fullRoot))
            {
                previews.Add(new TempCleanupTargetPreview(label, fullRoot, false, false, false, 0, 0, 0, "Directory does not exist."));
                continue;
            }

            SafeFileHandle? rootHandle = null;
            try
            {
                if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                        fullRoot,
                        out rootHandle,
                        out string canonicalRoot,
                        out bool isReparseOrInvalid,
                        out int win32Error))
                {
                    if (isReparseOrInvalid)
                    {
                        previews.Add(new TempCleanupTargetPreview(
                            label,
                            fullRoot,
                            DirectoryExists: true,
                            IsAccessible: false,
                            RequiresElevation: false,
                            EligibleFileCount: 0,
                            EligibleBytes: 0,
                            SkippedReparseOrLockedCount: 1,
                            DiagnosticMessage: "Target root or an ancestor is a reparse point/symlink and was refused."));
                    }
                    else
                    {
                        previews.Add(new TempCleanupTargetPreview(
                            label,
                            fullRoot,
                            DirectoryExists: true,
                            IsAccessible: false,
                            RequiresElevation: false,
                            EligibleFileCount: 0,
                            EligibleBytes: 0,
                            SkippedReparseOrLockedCount: 0,
                            DiagnosticMessage: new Win32Exception(win32Error).Message));
                    }

                    continue;
                }

                using (rootHandle)
                {
                    if (IsUnsafeCleanupRoot(canonicalRoot))
                    {
                        previews.Add(new TempCleanupTargetPreview(
                            label,
                            fullRoot,
                            DirectoryExists: true,
                            IsAccessible: false,
                            RequiresElevation: false,
                            EligibleFileCount: 0,
                            EligibleBytes: 0,
                            SkippedReparseOrLockedCount: 0,
                            DiagnosticMessage: "Resolved cleanup target points to a protected drive, OS, or profile root and was refused."));
                        continue;
                    }

                    string canonicalRootPrefix = EnsureTrailingSeparator(canonicalRoot);
                    int eligibleFiles = 0;
                    long eligibleBytes = 0;
                    int skippedCount = 0;
                    bool truncated = false;

                    ScanPinnedDirectory(
                        canonicalRoot,
                        canonicalRootPrefix,
                        cutoffUtc.UtcDateTime,
                        depth: 0,
                        ref remainingBudget,
                        ref truncated,
                        ref eligibleFiles,
                        ref eligibleBytes,
                        ref skippedCount,
                        cancellationToken);

                    string? diagnosticMsg = truncated
                        ? $"Temporary directory scan limit ({_maxScanEntries} entries or depth {MaxTraversalDepth}) reached; preview is partial."
                        : null;

                    previews.Add(new TempCleanupTargetPreview(
                        Label: label,
                        DirectoryPath: fullRoot,
                        DirectoryExists: true,
                        IsAccessible: true,
                        RequiresElevation: false,
                        EligibleFileCount: eligibleFiles,
                        EligibleBytes: eligibleBytes,
                        SkippedReparseOrLockedCount: skippedCount,
                        DiagnosticMessage: diagnosticMsg));
                }
            }
            catch (OperationCanceledException)
            {
                rootHandle?.Dispose();
                throw;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            {
                rootHandle?.Dispose();
                previews.Add(new TempCleanupTargetPreview(
                    label,
                    fullRoot,
                    DirectoryExists: true,
                    IsAccessible: false,
                    RequiresElevation: false,
                    EligibleFileCount: 0,
                    EligibleBytes: 0,
                    SkippedReparseOrLockedCount: 0,
                    DiagnosticMessage: ex.Message));
            }
        }

        int totalFiles = previews.Sum(p => p.EligibleFileCount);
        long totalBytes = previews.Sum(p => p.EligibleBytes);

        if ((request.Scope is TempCleanupScope.SystemTemp or TempCleanupScope.Both) && !isAdmin)
            validationErrors.Add("Administrator privileges are required to clean System Temp (auto-elevation is disabled).");
        if (previews.Count == 0 || previews.All(p => !p.IsAccessible))
            validationErrors.Add("No selected temporary directories are accessible.");

        bool canApply = validationErrors.Count == 0 && totalFiles > 0;
        string summary = validationErrors.Count > 0
            ? string.Join(" ", validationErrors.Distinct(StringComparer.Ordinal))
            : totalFiles == 0
                ? $"No files older than {request.MinimumAgeDays} day(s) found."
                : $"Planned {totalFiles} file(s) ({totalBytes / (1024d * 1024d):F2} MB) older than {request.MinimumAgeDays} day(s) across {previews.Count(p => p.IsAccessible)} accessible target(s).";

        return new TempCleanupPlan(
            Scope: request.Scope,
            MinimumAgeDays: request.MinimumAgeDays,
            CutoffUtc: cutoffUtc,
            CanApply: canApply,
            ValidationErrors: validationErrors,
            Targets: previews,
            TotalEligibleBytes: totalBytes,
            TotalEligibleFiles: totalFiles,
            Summary: summary);
    }

    private TempCleanupResult ExecuteTempCleanupCore(TempCleanupPlan plan, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        DateTimeOffset nowUtc = _utcNowProvider().ToUniversalTime();
        bool isAdmin = _isAdminProvider();

        if (!plan.CanApply ||
            plan.ValidationErrors.Count > 0 ||
            plan.TotalEligibleFiles <= 0 ||
            !Enum.IsDefined(plan.Scope) ||
            plan.MinimumAgeDays is < 1 or > MaxAllowedAgeDays ||
            plan.CutoffUtc == default ||
            plan.CutoffUtc.ToUniversalTime() > nowUtc.AddDays(-plan.MinimumAgeDays))
        {
            return new TempCleanupResult(
                false, false, 0, 0, 0, 0,
                [new SystemInventoryDiagnostic("PlanNotApplicable", "Temp cleanup plan failed fail-closed validation.")],
                "Temp cleanup refused: plan failed validation.",
                nowUtc);
        }

        if ((plan.Scope is TempCleanupScope.SystemTemp or TempCleanupScope.Both) && !isAdmin)
        {
            return new TempCleanupResult(
                false, false, 0, 0, 0, 0,
                [new SystemInventoryDiagnostic("ElevationRequired", "Administrator privileges are required to clean System Temp (auto-elevation is disabled).")],
                "Temp cleanup refused: Administrator privileges are required for System Temp.",
                nowUtc);
        }

        var allowedRoots = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach ((_, string rawPath, bool requiresAdmin) in SelectTargets(plan.Scope))
        {
            if (string.IsNullOrWhiteSpace(rawPath))
                continue;

            try
            {
                string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath));
                allowedRoots[normalized] = allowedRoots.TryGetValue(normalized, out bool existingReqAdmin)
                    ? existingReqAdmin || requiresAdmin
                    : requiresAdmin;
            }
            catch
            {
                // Ignore invalid configured target paths.
            }
        }

        var processedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diagnostics = new List<SystemInventoryDiagnostic>();
        int deleted = 0;
        long freedBytes = 0;
        int skippedLocked = 0;
        int skippedReparse = 0;
        int remainingBudget = _maxScanEntries;

        foreach (TempCleanupTargetPreview target in plan.Targets.Where(t => t.IsAccessible && t.DirectoryExists))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullRoot;
            try
            {
                fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.DirectoryPath));
            }
            catch (Exception ex)
            {
                skippedLocked++;
                diagnostics.Add(new("InvalidTargetRoot", ex.Message, target.DirectoryPath, ex.HResult));
                continue;
            }

            if (!allowedRoots.TryGetValue(fullRoot, out bool targetRequiresAdmin) || IsUnsafeCleanupRoot(fullRoot))
            {
                skippedLocked++;
                diagnostics.Add(new("UnauthorizedCleanupRoot", $"Refused unapproved or protected cleanup target '{fullRoot}'.", fullRoot));
                continue;
            }

            if (targetRequiresAdmin && !isAdmin)
            {
                skippedLocked++;
                diagnostics.Add(new("ElevationRequired", $"Administrator privileges are required to clean '{fullRoot}'.", fullRoot));
                continue;
            }

            if (!processedRoots.Add(fullRoot))
                continue;

            if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                    fullRoot,
                    out SafeFileHandle? rootHandle,
                    out string canonicalRoot,
                    out bool isRootReparseOrInvalid,
                    out int rootWin32Error))
            {
                if (isRootReparseOrInvalid)
                {
                    skippedReparse++;
                    diagnostics.Add(new("ReparsePointRejected", $"Cleanup root '{fullRoot}' or an ancestor is a reparse point or not a directory.", fullRoot));
                }
                else
                {
                    skippedLocked++;
                    diagnostics.Add(new("DirectoryAccessFailed", new Win32Exception(rootWin32Error).Message, fullRoot, rootWin32Error));
                }

                continue;
            }

            using (rootHandle)
            {
                if (IsUnsafeCleanupRoot(canonicalRoot))
                {
                    skippedLocked++;
                    diagnostics.Add(new("UnauthorizedCleanupRoot", $"Refused protected canonical cleanup target '{canonicalRoot}'.", canonicalRoot));
                    continue;
                }

                string canonicalRootPrefix = EnsureTrailingSeparator(canonicalRoot);
                bool truncated = false;
                DeletePinnedDirectoryFiles(
                    canonicalRoot,
                    canonicalRootPrefix,
                    plan.CutoffUtc.UtcDateTime,
                    depth: 0,
                    ref remainingBudget,
                    ref truncated,
                    ref deleted,
                    ref freedBytes,
                    ref skippedLocked,
                    ref skippedReparse,
                    diagnostics,
                    cancellationToken);

                if (truncated)
                {
                    diagnostics.Add(new(
                        "ScanLimitReached",
                        $"Temp cleanup reached the scan limit ({_maxScanEntries} entries or depth {MaxTraversalDepth}); run cleanup again to process remaining files.",
                        fullRoot));
                }
            }
        }

        bool isPartial = skippedLocked > 0 || skippedReparse > 0 || diagnostics.Count > 0;
        bool succeeded = deleted > 0 || (!isPartial && plan.TotalEligibleFiles == 0);
        string summary = $"Temp cleanup deleted {deleted} file(s) ({freedBytes / (1024d * 1024d):F2} MB freed); skipped locked/denied={skippedLocked}, reparse/hardlink={skippedReparse}{(diagnostics.Any(d => d.Code == "ScanLimitReached") ? " (truncated at scan limit)" : "")}.";

        return new TempCleanupResult(
            Succeeded: succeeded,
            IsPartial: isPartial,
            DeletedFileCount: deleted,
            FreedBytes: freedBytes,
            SkippedLockedOrAccessDeniedCount: skippedLocked,
            SkippedReparsePointCount: skippedReparse,
            Diagnostics: diagnostics,
            Summary: summary,
            CompletedAtUtc: _utcNowProvider());
    }

    private IReadOnlyList<(string Label, string RawPath, bool RequiresAdmin)> SelectTargets(TempCleanupScope scope) => scope switch
    {
        TempCleanupScope.UserTemp => [("User Temp (%TEMP%)", _userTempPath, false)],
        TempCleanupScope.SystemTemp => [("System Temp (%SystemRoot%\\Temp)", _systemTempPath, true)],
        TempCleanupScope.Both => [("User Temp (%TEMP%)", _userTempPath, false), ("System Temp (%SystemRoot%\\Temp)", _systemTempPath, true)],
        _ => []
    };

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    internal static bool IsUnsafeCleanupRoot(string rawOrFullPath)
    {
        if (!LocalPathSecurityGuard.TryValidateLocalPath(rawOrFullPath, "Cleanup root", out string fullPath, out _))
            return true;

        string normalized = Path.TrimEndingDirectorySeparator(fullPath);

        string? driveRoot = Path.GetPathRoot(normalized);
        if (string.IsNullOrEmpty(driveRoot) ||
            string.Equals(normalized, Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized + Path.DirectorySeparatorChar, driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalizedPrefix = EnsureTrailingSeparator(normalized);
        Environment.SpecialFolder[] ancestorSensitiveFolders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData
        ];

        foreach (Environment.SpecialFolder folder in ancestorSensitiveFolders)
        {
            string rawFolder = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(rawFolder))
                continue;

            string folderPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawFolder));
            if (string.Equals(normalized, folderPath, StringComparison.OrdinalIgnoreCase) ||
                folderPath.StartsWith(normalizedPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var protectedSubtrees = new List<string>();
        if (!string.IsNullOrWhiteSpace(windowsDir))
        {
            protectedSubtrees.Add(Path.Combine(windowsDir, "Prefetch"));
            protectedSubtrees.Add(Path.Combine(windowsDir, "SoftwareDistribution"));
            protectedSubtrees.Add(Path.Combine(windowsDir, "System32"));
            protectedSubtrees.Add(Path.Combine(windowsDir, "SysWOW64"));
            protectedSubtrees.Add(Path.Combine(windowsDir, "WinSxS"));
        }

        foreach (Environment.SpecialFolder subtreeFolder in new[]
        {
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.DesktopDirectory
        })
        {
            string rawFolder = Environment.GetFolderPath(subtreeFolder);
            if (!string.IsNullOrWhiteSpace(rawFolder))
                protectedSubtrees.Add(rawFolder);
        }

        foreach (string subtree in protectedSubtrees)
        {
            string protectedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(subtree));
            if (string.Equals(normalized, protectedPath, StringComparison.OrdinalIgnoreCase) ||
                normalized.StartsWith(EnsureTrailingSeparator(protectedPath), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void ScanPinnedDirectory(
        string canonicalDir,
        string canonicalRootPrefix,
        DateTime cutoffUtc,
        int depth,
        ref int remainingBudget,
        ref bool truncated,
        ref int eligibleFiles,
        ref long eligibleBytes,
        ref int skipped,
        CancellationToken cancellationToken)
    {
        if (depth > MaxTraversalDepth || remainingBudget <= 0)
        {
            truncated = true;
            return;
        }

        string currentPrefix = EnsureTrailingSeparator(canonicalDir);

        try
        {
            foreach (string sub in Directory.EnumerateDirectories(canonicalDir))
            {
                if (remainingBudget <= 0)
                {
                    truncated = true;
                    break;
                }

                remainingBudget--;
                cancellationToken.ThrowIfCancellationRequested();

                if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                        sub,
                        out SafeFileHandle? subHandle,
                        out string canonicalSub,
                        out bool isSubReparseOrInvalid,
                        out _))
                {
                    skipped++;
                    continue;
                }

                using (subHandle)
                {
                    if (!canonicalSub.StartsWith(canonicalRootPrefix, StringComparison.OrdinalIgnoreCase) ||
                        !canonicalSub.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        skipped++;
                        continue;
                    }

                    ScanPinnedDirectory(
                        canonicalSub,
                        canonicalRootPrefix,
                        cutoffUtc,
                        depth + 1,
                        ref remainingBudget,
                        ref truncated,
                        ref eligibleFiles,
                        ref eligibleBytes,
                        ref skipped,
                        cancellationToken);
                }
            }

            foreach (string file in Directory.EnumerateFiles(canonicalDir))
            {
                if (remainingBudget <= 0)
                {
                    truncated = true;
                    break;
                }

                remainingBudget--;

                cancellationToken.ThrowIfCancellationRequested();

                if (!WindowsSystemHealthNative.TryOpenVerifiedFile(
                        file,
                        canonicalRootPrefix,
                        currentPrefix,
                        forDelete: false,
                        out SafeFileHandle? fileHandle,
                        out DateTime lastWriteTimeUtc,
                        out long fileLength,
                        out _,
                        out _))
                {
                    skipped++;
                    continue;
                }

                using (fileHandle)
                {
                    if (lastWriteTimeUtc < cutoffUtc)
                    {
                        eligibleFiles++;
                        eligibleBytes += fileLength;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            skipped++;
        }
    }

    private static void DeletePinnedDirectoryFiles(
        string canonicalDir,
        string canonicalRootPrefix,
        DateTime cutoffUtc,
        int depth,
        ref int remainingBudget,
        ref bool truncated,
        ref int deleted,
        ref long freedBytes,
        ref int skippedLocked,
        ref int skippedReparse,
        List<SystemInventoryDiagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        if (depth > MaxTraversalDepth || remainingBudget <= 0)
        {
            truncated = true;
            return;
        }

        string currentPrefix = EnsureTrailingSeparator(canonicalDir);

        try
        {
            foreach (string sub in Directory.EnumerateDirectories(canonicalDir))
            {
                if (remainingBudget <= 0)
                {
                    truncated = true;
                    break;
                }

                remainingBudget--;
                cancellationToken.ThrowIfCancellationRequested();

                if (!WindowsSystemHealthNative.TryOpenPinnedDirectory(
                        sub,
                        out SafeFileHandle? subHandle,
                        out string canonicalSub,
                        out bool isSubReparseOrInvalid,
                        out _))
                {
                    if (isSubReparseOrInvalid)
                        skippedReparse++;
                    else
                        skippedLocked++;
                    continue;
                }

                using (subHandle)
                {
                    if (!canonicalSub.StartsWith(canonicalRootPrefix, StringComparison.OrdinalIgnoreCase) ||
                        !canonicalSub.StartsWith(currentPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        skippedReparse++;
                        continue;
                    }

                    DeletePinnedDirectoryFiles(
                        canonicalSub,
                        canonicalRootPrefix,
                        cutoffUtc,
                        depth + 1,
                        ref remainingBudget,
                        ref truncated,
                        ref deleted,
                        ref freedBytes,
                        ref skippedLocked,
                        ref skippedReparse,
                        diagnostics,
                        cancellationToken);
                }
            }

            foreach (string file in Directory.EnumerateFiles(canonicalDir))
            {
                if (remainingBudget <= 0)
                {
                    truncated = true;
                    break;
                }

                remainingBudget--;

                cancellationToken.ThrowIfCancellationRequested();

                if (!WindowsSystemHealthNative.TryOpenVerifiedFile(
                        file,
                        canonicalRootPrefix,
                        currentPrefix,
                        forDelete: true,
                        out SafeFileHandle? fileHandle,
                        out DateTime lastWriteTimeUtc,
                        out long fileLength,
                        out bool isReparseOrUnsafe,
                        out int openWin32Error))
                {
                    if (isReparseOrUnsafe)
                        skippedReparse++;
                    else if (openWin32Error != 2) // Ignore ERROR_FILE_NOT_FOUND race cleanly.
                        skippedLocked++;
                    continue;
                }

                using (fileHandle)
                {
                    if (lastWriteTimeUtc >= cutoffUtc)
                        continue;

                    if (WindowsSystemHealthNative.TryMarkHandleForDelete(fileHandle!, out _))
                    {
                        deleted++;
                        freedBytes += fileLength;
                    }
                    else
                    {
                        skippedLocked++;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            skippedLocked++;
            diagnostics.Add(new("DirectoryAccessFailed", ex.Message, canonicalDir, ex.HResult));
        }
    }

    private static string CombineOutput(string stdout, string stderr)
    {
        string std = stdout.Trim();
        string err = stderr.Trim();
        if (err.Length > 0 && std.Length > 0)
            return $"{std}{Environment.NewLine}{err}";
        return std.Length > 0 ? std : err;
    }
}
