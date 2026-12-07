using System.Security;

namespace WinForge.Core.Security;

/// <summary>
/// Shared local filesystem path validation helpers used across WinForge modules and platform providers.
/// Rejects relative paths, UNC paths, Win32 device namespaces, NTFS alternate data streams,
/// reserved DOS device names, control characters, reparse-point ancestors, and protected Windows system directories.
/// </summary>
public static class LocalPathSecurityGuard
{
    private static readonly HashSet<string> ReservedDosDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "CONIN$", "CONOUT$", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "COM¹", "COM²", "COM³",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
        "LPT¹", "LPT²", "LPT³"
    };

    public static bool TryValidateLocalPath(
        string? rawPath,
        string pathLabel,
        out string fullPath,
        out string? errorMessage)
    {
        string label = string.IsNullOrWhiteSpace(pathLabel) ? "Path" : pathLabel.Trim();
        fullPath = string.Empty;

        if (string.IsNullOrWhiteSpace(rawPath))
        {
            errorMessage = $"{label} is required.";
            return false;
        }

        string trimmed = rawPath.Trim();
        foreach (char ch in trimmed)
        {
            if (char.IsControl(ch))
            {
                errorMessage = $"{label} contains invalid control characters.";
                return false;
            }
        }

        if (trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
            trimmed.StartsWith("//", StringComparison.Ordinal))
        {
            errorMessage = $"Remote UNC and Win32 device paths are not permitted for {label.ToLowerInvariant()}.";
            return false;
        }

        // Enforce explicit drive-rooted paths up front (never resolve relative paths against CWD).
        if (trimmed.Length < 3 ||
            !char.IsAsciiLetter(trimmed[0]) ||
            trimmed[1] != ':' ||
            (trimmed[2] != Path.DirectorySeparatorChar && trimmed[2] != Path.AltDirectorySeparatorChar) ||
            trimmed.AsSpan(2).Contains(':'))
        {
            errorMessage = $"Only standard local drive paths without UNC, device prefixes, relative segments, or alternate data streams are permitted for {label.ToLowerInvariant()}.";
            return false;
        }

        foreach (string rawSegment in trimmed[3..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.None))
        {
            if (rawSegment is "." or "..")
            {
                errorMessage = $"{label} must not contain relative '.' or '..' traversal segments.";
                return false;
            }
        }

        try
        {
            fullPath = Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or SecurityException)
        {
            errorMessage = $"{label} is malformed: {ex.Message}";
            return false;
        }

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal) ||
            fullPath.Length < 3 ||
            !char.IsAsciiLetter(fullPath[0]) ||
            fullPath[1] != ':' ||
            fullPath[2] != Path.DirectorySeparatorChar ||
            fullPath.AsSpan(2).Contains(':'))
        {
            fullPath = string.Empty;
            errorMessage = $"Only standard local drive paths without UNC, device prefixes, or alternate data streams are permitted for {label.ToLowerInvariant()}.";
            return false;
        }

        if (ContainsReservedDosDeviceSegment(fullPath))
        {
            fullPath = string.Empty;
            errorMessage = $"Reserved Windows DOS device names are not permitted for {label.ToLowerInvariant()}.";
            return false;
        }

        errorMessage = null;
        return true;
    }

    public static bool HasReparsePointAncestor(
        string path,
        bool includeSelf = false,
        bool requireExistingAncestors = true)
    {
        if (string.IsNullOrWhiteSpace(path))
            return true;

        string normalized;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return true;
        }

        if (includeSelf)
        {
            try
            {
                FileAttributes selfAttrs = File.GetAttributes(normalized);
                if ((selfAttrs & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Non-existent target is safe for includeSelf checks (caller will verify ancestors below).
            }
            catch
            {
                return true;
            }
        }

        for (string? parent = Path.GetDirectoryName(normalized);
             !string.IsNullOrEmpty(parent);
             parent = Path.GetDirectoryName(parent))
        {
            try
            {
                FileAttributes parentAttrs = File.GetAttributes(parent);
                if ((parentAttrs & FileAttributes.ReparsePoint) != 0 ||
                    (parentAttrs & FileAttributes.Directory) == 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (requireExistingAncestors)
                    return true;
            }
            catch
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsProtectedSystemDirectory(string rawOrFullPath)
    {
        if (!TryValidateLocalPath(rawOrFullPath, "Target path", out string fullPath, out _))
            return true;

        string normalized = Path.TrimEndingDirectorySeparator(fullPath);
        string? driveRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(driveRoot) ||
            string.Equals(normalized, Path.TrimEndingDirectorySeparator(driveRoot), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(EnsureTrailingSeparator(normalized), driveRoot, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalizedPrefix = EnsureTrailingSeparator(normalized);

        Environment.SpecialFolder[] protectedFolders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData
        ];

        foreach (Environment.SpecialFolder folder in protectedFolders)
        {
            string rawFolder = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(rawFolder))
                continue;

            string protectedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawFolder));
            if (string.Equals(normalized, protectedPath, StringComparison.OrdinalIgnoreCase) ||
                normalizedPrefix.StartsWith(EnsureTrailingSeparator(protectedPath), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrWhiteSpace(windowsDir))
        {
            foreach (string subtreeName in new[] { "System32", "SysWOW64", "WinSxS" })
            {
                string subtreePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(windowsDir, subtreeName)));
                if (string.Equals(normalized, subtreePath, StringComparison.OrdinalIgnoreCase) ||
                    normalizedPrefix.StartsWith(EnsureTrailingSeparator(subtreePath), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsReservedDosDeviceSegment(string fullPath)
    {
        string withoutRoot = fullPath.Length > 3 ? fullPath[3..] : string.Empty;
        if (string.IsNullOrEmpty(withoutRoot))
            return false;

        foreach (string segment in withoutRoot.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            string trimmedSegment = segment.TrimEnd(' ', '.');
            int dotIdx = trimmedSegment.IndexOf('.');
            string stem = dotIdx >= 0 ? trimmedSegment[..dotIdx] : trimmedSegment;
            if (ReservedDosDeviceNames.Contains(stem))
                return true;
        }

        return false;
    }

    private static string EnsureTrailingSeparator(string path) =>
        path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;
}
