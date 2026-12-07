using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using WinForge.Core.SystemHealth;
using WinForge.Platform.Windows.SystemHealth;

namespace WinForge.Platform.Windows.Tests;

public sealed class WindowsSystemHealthProviderTests : IDisposable
{
    private readonly string _tempRoot;
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    public WindowsSystemHealthProviderTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"WinForge_SysMaint_Test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    [Fact]
    public void NormalizeOsEdition_MapsWindowsEditionsConsistently()
    {
        Assert.Equal("Pro", WindowsSystemInventoryProvider.NormalizeOsEdition("Professional"));
        Assert.Equal("Enterprise", WindowsSystemInventoryProvider.NormalizeOsEdition("EnterpriseS"));
        Assert.Equal("Education", WindowsSystemInventoryProvider.NormalizeOsEdition("Education"));
        Assert.Equal("Home", WindowsSystemInventoryProvider.NormalizeOsEdition("Core"));
        Assert.Equal("Unknown", WindowsSystemInventoryProvider.NormalizeOsEdition(" "));
    }

    [Fact]
    public async Task TempCleanupProvider_IsolatesAgeCutoffAndPreservesRecentFiles()
    {
        string userTemp = Path.Combine(_tempRoot, "UserTemp");
        string sysTemp = Path.Combine(_tempRoot, "SysTemp");
        Directory.CreateDirectory(userTemp);
        Directory.CreateDirectory(sysTemp);

        string oldFile = Path.Combine(userTemp, "stale.tmp");
        string recentFile = Path.Combine(userTemp, "recent.tmp");
        File.WriteAllText(oldFile, "old-content-bytes");
        File.WriteAllText(recentFile, "recent-keep");
        File.SetLastWriteTimeUtc(oldFile, FixedNow.AddDays(-14).UtcDateTime);
        File.SetLastWriteTimeUtc(recentFile, FixedNow.AddDays(-1).UtcDateTime);

        var provider = new WindowsSystemMaintenanceProvider(userTemp, sysTemp, () => FixedNow, isAdminProvider: () => false);

        var plan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, MinimumAgeDays: 7));
        Assert.True(plan.CanApply);
        Assert.Equal(1, plan.TotalEligibleFiles);

        var result = await provider.ExecuteTempCleanupAsync(plan);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.DeletedFileCount);
        Assert.False(File.Exists(oldFile));
        Assert.True(File.Exists(recentFile));
    }

    [Fact]
    public async Task RunReadOnlyIntegrityCheckAsync_WhenNonAdmin_RefusesWithoutProcessLaunch_AndCancellationPropagates()
    {
        var provider = new WindowsSystemMaintenanceProvider(_tempRoot, _tempRoot, () => FixedNow, isAdminProvider: () => false);

        var result = await provider.RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind.SfcVerifyOnly);
        Assert.False(result.Executed);
        Assert.True(result.RequiresElevation);
        Assert.Contains(result.Diagnostics, d => d.Code == "ElevationRequired");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            provider.RunReadOnlyIntegrityCheckAsync(SystemIntegrityCheckKind.DismCheckHealth, cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new WindowsSystemInventoryProvider().CollectAsync(cts.Token));
    }

    [Fact]
    public async Task ExecuteTempCleanup_ForgedPlanAgeOrFutureCutoff_RefusesWithoutDeletingFiles()
    {
        string userTemp = Path.Combine(_tempRoot, "UserTemp_Forged");
        Directory.CreateDirectory(userTemp);
        string oldFile = Path.Combine(userTemp, "stale.tmp");
        File.WriteAllText(oldFile, "preserve-me");
        File.SetLastWriteTimeUtc(oldFile, FixedNow.AddDays(-30).UtcDateTime);

        var provider = new WindowsSystemMaintenanceProvider(userTemp, userTemp, () => FixedNow, isAdminProvider: () => false);
        TempCleanupPlan validPlan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, MinimumAgeDays: 7));
        Assert.True(validPlan.CanApply);

        var badAgePlan = validPlan with { MinimumAgeDays = 0 };
        var badAgeResult = await provider.ExecuteTempCleanupAsync(badAgePlan);
        Assert.False(badAgeResult.Succeeded);
        Assert.Contains(badAgeResult.Diagnostics, d => d.Code == "PlanNotApplicable");
        Assert.True(File.Exists(oldFile));

        var badCutoffPlan = validPlan with { CutoffUtc = FixedNow.AddDays(-1) };
        var badCutoffResult = await provider.ExecuteTempCleanupAsync(badCutoffPlan);
        Assert.False(badCutoffResult.Succeeded);
        Assert.Contains(badCutoffResult.Diagnostics, d => d.Code == "PlanNotApplicable");
        Assert.True(File.Exists(oldFile));
    }

    [Fact]
    public async Task TempCleanupProvider_SkipsHardlinksAndNtfsJunctionTargets()
    {
        string userTemp = Path.Combine(_tempRoot, "UserTemp_Reparse");
        string outsideDir = Path.Combine(_tempRoot, "OutsideTarget");
        Directory.CreateDirectory(userTemp);
        Directory.CreateDirectory(outsideDir);

        string outsideProtected = Path.Combine(outsideDir, "protected.tmp");
        File.WriteAllText(outsideProtected, "outside-secret");
        File.SetLastWriteTimeUtc(outsideProtected, FixedNow.AddDays(-30).UtcDateTime);

        // Hardlink inside UserTemp pointing to outsideProtected (NumberOfLinks == 2)
        string hardlinkInTemp = Path.Combine(userTemp, "hardlink.tmp");
        Assert.True(CreateHardLinkW(hardlinkInTemp, outsideProtected, nint.Zero));

        // NTFS junction inside UserTemp pointing to outsideDir
        string junctionPath = Path.Combine(userTemp, "junction_out");
        await CreateNtfsJunctionAsync(junctionPath, outsideDir);
        Assert.True(Directory.Exists(junctionPath));

        // Ordinary old file inside a nested subdirectory of UserTemp should still be planned & deleted cleanly.
        string nestedDir = Path.Combine(userTemp, "nested", "level2");
        Directory.CreateDirectory(nestedDir);
        string normalOld = Path.Combine(nestedDir, "normal_stale.tmp");
        File.WriteAllText(normalOld, "delete-me");
        File.SetLastWriteTimeUtc(normalOld, FixedNow.AddDays(-30).UtcDateTime);

        var provider = new WindowsSystemMaintenanceProvider(userTemp, userTemp, () => FixedNow, isAdminProvider: () => false);
        TempCleanupPlan plan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, MinimumAgeDays: 7));

        Assert.True(plan.CanApply);
        Assert.Equal(1, plan.TotalEligibleFiles);

        TempCleanupResult result = await provider.ExecuteTempCleanupAsync(plan);
        Assert.True(result.Succeeded);
        Assert.Equal(1, result.DeletedFileCount);
        Assert.True(result.SkippedReparsePointCount >= 2);
        Assert.False(File.Exists(normalOld));
        Assert.True(File.Exists(hardlinkInTemp));
        Assert.True(File.Exists(outsideProtected));
    }

    [Fact]
    public async Task TempCleanupProvider_RejectsAncestorNtfsJunctionOnCleanupRoot()
    {
        string outsideRoot = Path.Combine(_tempRoot, "OutsideAncestorTarget");
        string outsideLeaf = Path.Combine(outsideRoot, "leaf");
        Directory.CreateDirectory(outsideLeaf);

        string outsideOldFile = Path.Combine(outsideLeaf, "secret.tmp");
        File.WriteAllText(outsideOldFile, "must-not-be-deleted");
        File.SetLastWriteTimeUtc(outsideOldFile, FixedNow.AddDays(-30).UtcDateTime);

        string ancestorJunction = Path.Combine(_tempRoot, "AncestorJunction");
        await CreateNtfsJunctionAsync(ancestorJunction, outsideRoot);
        Assert.True(Directory.Exists(ancestorJunction));

        string disguisedTempRoot = Path.Combine(ancestorJunction, "leaf");
        var provider = new WindowsSystemMaintenanceProvider(disguisedTempRoot, disguisedTempRoot, () => FixedNow, isAdminProvider: () => false);

        TempCleanupPlan plan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, MinimumAgeDays: 7));
        Assert.False(plan.CanApply);
        Assert.False(Assert.Single(plan.Targets).IsAccessible);
        Assert.Equal(0, plan.TotalEligibleFiles);

        // Even if a plan is forged with IsAccessible = true, Execute must reject the ancestor junction too.
        TempCleanupPlan forgedPlan = plan with
        {
            CanApply = true,
            ValidationErrors = [],
            TotalEligibleFiles = 1,
            TotalEligibleBytes = 10,
            Targets =
            [
                new TempCleanupTargetPreview("Forged", disguisedTempRoot, true, true, false, 1, 10, 0)
            ]
        };
        TempCleanupResult execResult = await provider.ExecuteTempCleanupAsync(forgedPlan);
        Assert.False(execResult.Succeeded);
        Assert.Equal(0, execResult.DeletedFileCount);
        Assert.True(execResult.SkippedReparsePointCount >= 1);
        Assert.True(File.Exists(outsideOldFile));
    }

    [Fact]
    public async Task TempCleanupProvider_EnforcesMaxAgeNonAdminSystemTempAndCancellation()
    {
        string userTemp = Path.Combine(_tempRoot, "UserTemp_Gating");
        string sysTemp = Path.Combine(_tempRoot, "SysTemp_Gating");
        Directory.CreateDirectory(userTemp);
        Directory.CreateDirectory(sysTemp);

        string userOld = Path.Combine(userTemp, "u.tmp");
        string sysOld = Path.Combine(sysTemp, "s.tmp");
        File.WriteAllText(userOld, "user");
        File.WriteAllText(sysOld, "sys");
        File.SetLastWriteTimeUtc(userOld, FixedNow.AddDays(-20).UtcDateTime);
        File.SetLastWriteTimeUtc(sysOld, FixedNow.AddDays(-20).UtcDateTime);

        var nonAdminProvider = new WindowsSystemMaintenanceProvider(userTemp, sysTemp, () => FixedNow, isAdminProvider: () => false);

        // Exceeding MaxAllowedAgeDays (3650) directly on provider must fail closed without throwing ArgumentOutOfRangeException.
        TempCleanupPlan overMaxPlan = await nonAdminProvider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, WindowsSystemMaintenanceProvider.MaxAllowedAgeDays + 1));
        Assert.False(overMaxPlan.CanApply);
        Assert.NotEmpty(overMaxPlan.ValidationErrors);

        // Non-admin SystemTemp and Both must fail closed even when sysTemp directory ACL allows reading.
        TempCleanupPlan sysPlan = await nonAdminProvider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.SystemTemp, MinimumAgeDays: 7));
        Assert.False(sysPlan.CanApply);
        Assert.True(Assert.Single(sysPlan.Targets).RequiresElevation);
        Assert.False(Assert.Single(sysPlan.Targets).IsAccessible);

        TempCleanupPlan bothPlan = await nonAdminProvider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.Both, MinimumAgeDays: 7));
        Assert.False(bothPlan.CanApply);
        Assert.NotEmpty(bothPlan.ValidationErrors);

        // Forged non-admin execution targeting SystemTemp is refused fail-closed.
        TempCleanupResult sysExec = await nonAdminProvider.ExecuteTempCleanupAsync(sysPlan with
        {
            CanApply = true,
            ValidationErrors = [],
            TotalEligibleFiles = 1,
            TotalEligibleBytes = 3,
            Targets = [new TempCleanupTargetPreview("System Temp", sysTemp, true, true, true, 1, 3, 0)]
        });
        Assert.False(sysExec.Succeeded);
        Assert.Contains(sysExec.Diagnostics, d => d.Code == "ElevationRequired");
        Assert.True(File.Exists(sysOld));

        // Pre-canceled token propagates OperationCanceledException for both Plan and Execute.
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            nonAdminProvider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, 7), cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            nonAdminProvider.ExecuteTempCleanupAsync(bothPlan, cts.Token));
    }

    private async Task CreateNtfsJunctionAsync(string junctionPath, string targetDir)
    {
        using var proc = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            WorkingDirectory = _tempRoot,
            ArgumentList = { "/c", "mklink", "/J", junctionPath, targetDir },
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        })!;

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await proc.WaitForExitAsync(waitCts.Token);
        await Task.WhenAll(stdoutTask, stderrTask);
        string stderr = await stderrTask;
        Assert.True(proc.ExitCode == 0, $"mklink /J failed ({proc.ExitCode}): {stderr}");
    }

    [Fact]
    public async Task ExecuteTempCleanup_UnauthorizedRootAndScanLimitTruncation_ReportDiagnosticsAndPartialState()
    {
        string userTemp = Path.Combine(_tempRoot, "UserTemp_Truncate");
        string unauthorizedOutside = Path.Combine(_tempRoot, "UnauthorizedDir");
        Directory.CreateDirectory(userTemp);
        Directory.CreateDirectory(unauthorizedOutside);

        string outsideFile = Path.Combine(unauthorizedOutside, "stay.tmp");
        File.WriteAllText(outsideFile, "keep-me");
        File.SetLastWriteTimeUtc(outsideFile, FixedNow.AddDays(-30).UtcDateTime);

        for (int i = 0; i < 3; i++)
        {
            string f = Path.Combine(userTemp, $"old_{i}.tmp");
            File.WriteAllText(f, "old-bytes");
            File.SetLastWriteTimeUtc(f, FixedNow.AddDays(-30).UtcDateTime);
        }

        var provider = new WindowsSystemMaintenanceProvider(userTemp, userTemp, () => FixedNow, isAdminProvider: () => false, maxScanEntries: 2);

        TempCleanupPlan plan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.UserTemp, MinimumAgeDays: 7));
        Assert.True(plan.CanApply);
        Assert.Equal(2, plan.TotalEligibleFiles);
        Assert.Contains("scan limit", Assert.Single(plan.Targets).DiagnosticMessage ?? "", StringComparison.OrdinalIgnoreCase);

        TempCleanupResult exec = await provider.ExecuteTempCleanupAsync(plan);
        Assert.True(exec.Succeeded);
        Assert.True(exec.IsPartial);
        Assert.Equal(2, exec.DeletedFileCount);
        Assert.Contains(exec.Diagnostics, d => d.Code == "ScanLimitReached");
        Assert.Single(Directory.GetFiles(userTemp));

        var forgedUnauthorizedPlan = new TempCleanupPlan(
            TempCleanupScope.UserTemp,
            7,
            FixedNow.AddDays(-7),
            CanApply: true,
            ValidationErrors: [],
            Targets: [new TempCleanupTargetPreview("Unauthorized", unauthorizedOutside, true, true, false, 1, 7, 0)],
            TotalEligibleBytes: 7,
            TotalEligibleFiles: 1,
            Summary: "Unauthorized root");

        TempCleanupResult unauthExec = await provider.ExecuteTempCleanupAsync(forgedUnauthorizedPlan);
        Assert.False(unauthExec.Succeeded);
        Assert.Contains(unauthExec.Diagnostics, d => d.Code == "UnauthorizedCleanupRoot");
        Assert.True(File.Exists(outsideFile));
    }

    [Fact]
    public async Task IsUnsafeCleanupRoot_RejectsDriveOsProfileAndProtectedSubtrees_WhileAllowingRealTempDirs()
    {
        string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.GetPathRoot(winDir)!));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(winDir));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.Combine(winDir, "Prefetch")));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.Combine(winDir, "SoftwareDistribution")));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinForge", "trust")));
        Assert.True(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Test")));

        Assert.False(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.GetTempPath()));
        Assert.False(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.Combine(winDir, "Temp")));
        Assert.False(WindowsSystemMaintenanceProvider.IsUnsafeCleanupRoot(Path.Combine(_tempRoot, "UserTemp")));

        var protectedProvider = new WindowsSystemMaintenanceProvider(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.Combine(winDir, "Prefetch"),
            () => FixedNow,
            isAdminProvider: () => true);

        TempCleanupPlan unsafePlan = await protectedProvider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.Both, MinimumAgeDays: 7));
        Assert.False(unsafePlan.CanApply);
        Assert.All(unsafePlan.Targets, t => Assert.False(t.IsAccessible));
    }

    [Fact]
    public async Task TempCleanupScopeBoth_WhenUserTempExhaustsExactBudget_MarksSystemTempTruncatedAndPartial()
    {
        string userTemp = Path.Combine(_tempRoot, "Both_UserTemp");
        string sysTemp = Path.Combine(_tempRoot, "Both_SysTemp");
        Directory.CreateDirectory(userTemp);
        Directory.CreateDirectory(sysTemp);

        for (int i = 0; i < 2; i++)
        {
            string uf = Path.Combine(userTemp, $"user_{i}.tmp");
            File.WriteAllText(uf, "u");
            File.SetLastWriteTimeUtc(uf, FixedNow.AddDays(-30).UtcDateTime);
        }

        string sysFile = Path.Combine(sysTemp, "sys_0.tmp");
        File.WriteAllText(sysFile, "s");
        File.SetLastWriteTimeUtc(sysFile, FixedNow.AddDays(-30).UtcDateTime);

        var provider = new WindowsSystemMaintenanceProvider(userTemp, sysTemp, () => FixedNow, isAdminProvider: () => true, maxScanEntries: 2);

        TempCleanupPlan plan = await provider.PlanTempCleanupAsync(new TempCleanupPlanRequest(TempCleanupScope.Both, MinimumAgeDays: 7));
        Assert.True(plan.CanApply);
        Assert.Equal(2, plan.TotalEligibleFiles);
        Assert.Contains("scan limit", plan.Targets[1].DiagnosticMessage ?? "", StringComparison.OrdinalIgnoreCase);

        TempCleanupResult exec = await provider.ExecuteTempCleanupAsync(plan);
        Assert.True(exec.Succeeded);
        Assert.True(exec.IsPartial);
        Assert.Equal(2, exec.DeletedFileCount);
        Assert.Contains(exec.Diagnostics, d => d.Code == "ScanLimitReached");
        Assert.True(File.Exists(sysFile));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string lpFileName, string lpExistingFileName, nint lpSecurityAttributes);
}
