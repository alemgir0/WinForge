using WinForge.Core.Security;

namespace WinForge.Core.Tests;

public sealed class LocalPathSecurityGuardTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("logs.json")]
    [InlineData(@"C:\Temp\..\out.json")]
    [InlineData(@"C:\Temp\.\out.json")]
    [InlineData(@"\\server\share\logs.json")]
    [InlineData("//server/share/logs.json")]
    [InlineData(@"\\?\C:\Temp\logs.json")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"C:\Temp\logs.json:hiddenstream")]
    [InlineData("C:relative\\path.json")]
    [InlineData(@"C:\Temp\CON.json")]
    [InlineData(@"C:\Temp\CONIN$.json")]
    [InlineData(@"C:\Temp\CONOUT$")]
    [InlineData("C:\\Temp\\COM\u00B9.txt")]
    [InlineData("C:\\Temp\\LPT\u00B3.json")]
    [InlineData(@"C:\Temp\NUL\logs.json")]
    [InlineData(@"C:\Temp\bad\0name.json")]
    public void TryValidateLocalPath_RejectsUnsafeOrMalformedPaths(string? candidate)
    {
        string? normalizedCandidate = candidate?.Replace(@"\0", "\0");
        bool ok = LocalPathSecurityGuard.TryValidateLocalPath(normalizedCandidate, "Export file", out string fullPath, out string? error);

        Assert.False(ok);
        Assert.Equal(string.Empty, fullPath);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Fact]
    public void TryValidateLocalPath_AcceptsStandardLocalDrivePath()
    {
        string raw = Path.Combine(Path.GetTempPath(), "winforge-path-guard-check.json");
        bool ok = LocalPathSecurityGuard.TryValidateLocalPath($"  {raw}  ", "Export file", out string fullPath, out string? error);

        Assert.True(ok);
        Assert.Null(error);
        Assert.Equal(Path.GetFullPath(raw), fullPath);
    }

    [Fact]
    public void IsProtectedSystemDirectory_BlocksDriveRootWindowsAndProgramFiles()
    {
        string systemDriveRoot = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows))!;
        Assert.True(LocalPathSecurityGuard.IsProtectedSystemDirectory(systemDriveRoot));
        Assert.True(LocalPathSecurityGuard.IsProtectedSystemDirectory(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
        Assert.True(LocalPathSecurityGuard.IsProtectedSystemDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "out.json")));
        Assert.True(LocalPathSecurityGuard.IsProtectedSystemDirectory(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)));
        Assert.True(LocalPathSecurityGuard.IsProtectedSystemDirectory(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        Assert.False(LocalPathSecurityGuard.IsProtectedSystemDirectory(@"C:\WindowsEvil\out.json"));
        Assert.False(LocalPathSecurityGuard.IsProtectedSystemDirectory(Path.Combine(Path.GetTempPath(), "WinForge", "export.json")));
    }

    [Fact]
    public void HasReparsePointAncestor_AllowsNormalTempDirAndDetectsMissingAncestors()
    {
        string existing = Path.Combine(Path.GetTempPath(), "WinForgeNonExistentTarget.json");
        Assert.False(LocalPathSecurityGuard.HasReparsePointAncestor(existing, includeSelf: true, requireExistingAncestors: true));

        string missingParentTarget = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}", "nested.json");
        Assert.True(LocalPathSecurityGuard.HasReparsePointAncestor(missingParentTarget, includeSelf: true, requireExistingAncestors: true));
        Assert.False(LocalPathSecurityGuard.HasReparsePointAncestor(missingParentTarget, includeSelf: true, requireExistingAncestors: false));

        // Regular file acting as a parent directory ancestor must fail closed.
        string fileAsParent = Path.Combine(Path.GetTempPath(), $"winforge-file-ancestor-{Guid.NewGuid():N}.txt");
        File.WriteAllText(fileAsParent, "x");
        try
        {
            Assert.True(LocalPathSecurityGuard.HasReparsePointAncestor(
                Path.Combine(fileAsParent, "child.json"),
                includeSelf: true,
                requireExistingAncestors: false));
        }
        finally
        {
            File.Delete(fileAsParent);
        }
    }
}
