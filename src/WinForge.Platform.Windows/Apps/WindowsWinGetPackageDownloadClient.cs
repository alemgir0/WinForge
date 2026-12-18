using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using WinForge.Core.Apps;

namespace WinForge.Platform.Windows.Apps;

internal sealed record WinGetProcessInvocation(
    string FileName,
    string WorkingDirectory,
    bool UseShellExecute,
    bool CreateNoWindow,
    IReadOnlyList<string> ArgumentList);

internal sealed record WinGetProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);

internal interface IWinGetProcessRunner
{
    Task<WinGetProcessResult> RunAsync(
        WinGetProcessInvocation invocation,
        CancellationToken cancellationToken);
}

/// <summary>
/// Executes narrowly scoped 'winget download' invocations into an isolated staging directory.
/// Never invokes cmd.exe/PowerShell, never passes --ignore-security-hash, and never auto-accepts agreements.
/// </summary>
public sealed partial class WindowsWinGetPackageDownloadClient : IOfflinePackageDownloadClient
{
    private readonly IWinGetProcessRunner _runner;
    private readonly TimeSpan _timeout;

    public WindowsWinGetPackageDownloadClient()
        : this(new SystemWinGetProcessRunner(), OfflinePackageBuildLimits.Default.PerPackageDownloadTimeout)
    {
    }

    internal WindowsWinGetPackageDownloadClient(IWinGetProcessRunner runner, TimeSpan timeout)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _timeout = timeout;
    }

    public async Task<PackageDownloadAdapterResult> DownloadAsync(
        PackageDownloadRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.PackageId) ||
            string.IsNullOrWhiteSpace(request.SourceName) ||
            string.IsNullOrWhiteSpace(request.PinnedVersion) ||
            string.IsNullOrWhiteSpace(request.StagingDirectory))
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "InvalidDownloadRequest",
                ErrorMessage: "PackageId, SourceName, PinnedVersion, and StagingDirectory are required.");
        }

        if (string.Equals(request.PinnedVersion.Trim(), "latest", StringComparison.OrdinalIgnoreCase))
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "UnpinnedVersionRejected",
                ErrorMessage: "Moving 'latest' version markers are prohibited; an exact version must be pinned.");
        }

        string? winGetPath = ResolveWinGetExecutablePath(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (winGetPath is null)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "WinGetPathUnresolved",
                ErrorMessage: "The per-user WinGet App Execution Alias path could not be resolved; bare-name PATH lookup is not used.");
        }

        try
        {
            Directory.CreateDirectory(request.StagingDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "StagingDirectoryUnavailable",
                ErrorMessage: "The staging directory could not be created or accessed.",
                ExitCode: ex.HResult);
        }

        var invocation = BuildInvocation(request, winGetPath);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);

        WinGetProcessResult processResult;
        try
        {
            processResult = await _runner.RunAsync(invocation, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.TimedOut,
                [],
                ErrorCode: "DownloadTimedOut",
                ErrorMessage: $"Download of '{request.PackageId}' ({request.PinnedVersion}) exceeded the timeout limit.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (FileNotFoundException ex)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "WinGetNotFound",
                ErrorMessage: "WinGet App Execution Alias was not found at the fixed per-user path; install or repair App Installer for this user.",
                ExitCode: ex.HResult);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "WinGetAccessDenied",
                ErrorMessage: "Access to the WinGet App Execution Alias at the fixed per-user path was denied.",
                ExitCode: ex.HResult);
        }
        catch (WinGetPathInaccessibleException ex)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "WinGetPathInaccessible",
                ErrorMessage: "The WinGet App Execution Alias path could not be inspected.",
                ExitCode: ex.HResult);
        }
        catch (Win32Exception ex)
        {
            return ClassifyLaunchFailure(ex);
        }
        catch (Exception ex)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "WinGetInvocationFailed",
                ErrorMessage: "Failed to launch winget download process.",
                ExitCode: ex.HResult);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (processResult.ExitCode != 0)
        {
            string combined = $"{processResult.StandardOutput}\n{processResult.StandardError}";
            if (IndicatesAgreementOrAuthenticationRequired(combined))
            {
                return new PackageDownloadAdapterResult(
                    PackageDownloadStatus.Failed,
                    [],
                    ErrorCode: "AgreementsOrAuthenticationRequired",
                    ErrorMessage: "Download stopped because package/source agreements or authentication prompts are required and are never accepted automatically.",
                    ExitCode: processResult.ExitCode);
            }

            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "DownloadProcessFailed",
                ErrorMessage: $"WinGet download exited with non-zero code {processResult.ExitCode} (0x{processResult.ExitCode:X8}).",
                ExitCode: processResult.ExitCode);
        }

        return InspectStagingAfterSuccess(request);
    }

    /// <summary>
    /// Resolves the fixed per-user WinGet App Execution Alias path
    /// (%LOCALAPPDATA%\Microsoft\WindowsApps\winget.exe) instead of a bare-name PATH/current-directory lookup.
    /// Returns null when the profile path is unavailable or not fully qualified.
    /// </summary>
    internal static string? ResolveWinGetExecutablePath(string? localAppDataPath)
    {
        if (string.IsNullOrWhiteSpace(localAppDataPath) || !Path.IsPathFullyQualified(localAppDataPath))
        {
            return null;
        }

        return Path.Combine(localAppDataPath, "Microsoft", "WindowsApps", "winget.exe");
    }

    internal static WinGetProcessInvocation BuildInvocation(PackageDownloadRequest request, string winGetExecutablePath)
    {
        var args = new List<string>
        {
            "download",
            "--id",
            request.PackageId,
            "--exact",
            "--source",
            request.SourceName,
            "--version",
            request.PinnedVersion,
            "--architecture",
            FormatArchitecture(request.Architecture),
            "--download-directory",
            request.StagingDirectory,
            "--disable-interactivity"
        };

        return new WinGetProcessInvocation(
            FileName: winGetExecutablePath,
            WorkingDirectory: Environment.SystemDirectory,
            UseShellExecute: false,
            CreateNoWindow: true,
            ArgumentList: args);
    }

    internal static PackageDownloadAdapterResult InspectStagingAfterSuccess(PackageDownloadRequest request)
    {
        if (!Directory.Exists(request.StagingDirectory))
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "MissingDownloadedFile",
                ErrorMessage: "Staging directory does not exist after download finished.",
                ExitCode: 0);
        }

        var allFiles = Directory.GetFiles(request.StagingDirectory, "*", SearchOption.AllDirectories);
        var yamlFiles = allFiles
            .Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) ||
                        f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        ParsedYamlManifest? rootManifest = null;
        string rootDirFull = Path.GetFullPath(request.StagingDirectory);

        foreach (string yamlPath in yamlFiles)
        {
            string? parentDir = Path.GetDirectoryName(Path.GetFullPath(yamlPath));
            if (string.Equals(parentDir, rootDirFull, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    string yamlContent = File.ReadAllText(yamlPath);
                    rootManifest = ParseWinGetDownloadedManifest(yamlContent);
                }
                catch
                {
                    // Ignore malformed YAML; upstream hash will fall back to unavailable/recorded-only.
                }
            }

            try
            {
                File.Delete(yamlPath);
            }
            catch
            {
                // Ignore best-effort cleanup of companion YAML in staging.
            }
        }

        var remainingFiles = Directory.GetFiles(request.StagingDirectory, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) &&
                        !f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (remainingFiles.Length == 0)
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "MissingDownloadedFile",
                ErrorMessage: "WinGet download exited with code 0, but no installer file was created in the staging directory.",
                ExitCode: 0);
        }

        var stagedFiles = new List<StagedInstallerFile>(remainingFiles.Length);
        string? primaryExpectedSha256 = null;
        string? resolvedInstallerType = request.InstallerType;
        string requestedArchText = FormatArchitecture(request.Architecture);

        foreach (string fullFilePath in remainingFiles)
        {
            var info = new FileInfo(fullFilePath);
            if (info.Length <= 0)
            {
                return new PackageDownloadAdapterResult(
                    PackageDownloadStatus.Failed,
                    [],
                    ErrorCode: "EmptyDownloadedFile",
                    ErrorMessage: $"Downloaded file '{info.Name}' is 0 bytes.",
                    ExitCode: 0);
            }

            string relativeInStaging = Path.GetRelativePath(rootDirFull, fullFilePath)
                .Replace('\\', '/');
            bool isDependency = relativeInStaging.StartsWith("Dependencies/", StringComparison.OrdinalIgnoreCase);

            string? expectedSha256 = null;
            if (!isDependency && rootManifest is not null)
            {
                var matchedInstaller = MatchInstallerBlock(rootManifest, requestedArchText, info.Name, request.InstallerType);
                expectedSha256 = matchedInstaller?.Sha256;
                primaryExpectedSha256 ??= expectedSha256;
                if (!string.IsNullOrWhiteSpace(matchedInstaller?.InstallerType))
                    resolvedInstallerType = matchedInstaller.InstallerType;
            }

            stagedFiles.Add(new StagedInstallerFile(
                relativeInStaging,
                info.Name,
                info.Length,
                expectedSha256,
                isDependency,
                DependencyPackageId: null));
        }

        if (!stagedFiles.Any(f => !f.IsDependency))
        {
            return new PackageDownloadAdapterResult(
                PackageDownloadStatus.Failed,
                [],
                ErrorCode: "MissingPrimaryInstallerFile",
                ErrorMessage: "No primary installer file was found in the staging directory.",
                ExitCode: 0);
        }

        bool isBootstrap = string.Equals(resolvedInstallerType, "burn", StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(resolvedInstallerType, "exe", StringComparison.OrdinalIgnoreCase) &&
                           stagedFiles.Where(f => !f.IsDependency).All(f => f.FileSizeBytes < 512 * 1024);

        return new PackageDownloadAdapterResult(
            PackageDownloadStatus.Downloaded,
            stagedFiles,
            UpstreamExpectedSha256: primaryExpectedSha256,
            ResolvedInstallerType: resolvedInstallerType,
            MinimumOsVersion: rootManifest?.MinimumOsVersion,
            IsWebBootstrapInstaller: isBootstrap,
            DiscoveredDependencies: rootManifest?.Dependencies,
            ExitCode: 0);
    }

    internal static ParsedYamlManifest ParseWinGetDownloadedManifest(string yamlText)
    {
        string? rootInstallerType = null;
        string? minimumOsVersion = null;
        var installers = new List<ParsedYamlInstaller>();
        var dependencies = new List<PackageDependencyRecord>();

        string[] lines = yamlText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        bool inInstallers = false;
        int installerItemIndent = -1;
        bool inDependencies = false;
        string? currentDepSection = null;
        string? pendingPackageDepId = null;

        string? currentArch = null;
        string? currentType = null;
        string? currentUrl = null;
        string? currentSha256 = null;

        void FlushInstaller()
        {
            if (currentArch is not null || currentUrl is not null || currentSha256 is not null)
            {
                installers.Add(new ParsedYamlInstaller(
                    currentArch,
                    currentType ?? rootInstallerType,
                    currentUrl,
                    currentSha256));
                currentArch = null;
                currentType = null;
                currentUrl = null;
                currentSha256 = null;
            }
        }

        void FlushPendingPackageDep()
        {
            if (!string.IsNullOrWhiteSpace(pendingPackageDepId))
            {
                if (dependencies.All(d => !(d.Kind == PackageDependencyKind.Package && string.Equals(d.Id, pendingPackageDepId, StringComparison.OrdinalIgnoreCase))))
                {
                    dependencies.Add(new PackageDependencyRecord(PackageDependencyKind.Package, pendingPackageDepId));
                }

                pendingPackageDepId = null;
            }
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                continue;

            int indent = rawLine.Length - rawLine.TrimStart().Length;

            if (indent == 0 && !trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushPendingPackageDep();
                FlushInstaller();
                inInstallers = false;
                installerItemIndent = -1;
                inDependencies = false;
                currentDepSection = null;

                if (TrySplitKeyValue(trimmed, out string key, out string val))
                {
                    if (key.Equals("InstallerType", StringComparison.OrdinalIgnoreCase))
                        rootInstallerType = Unquote(val);
                    else if (key.Equals("MinimumOSVersion", StringComparison.OrdinalIgnoreCase))
                        minimumOsVersion = Unquote(val);
                    else if (key.Equals("Installers", StringComparison.OrdinalIgnoreCase))
                        inInstallers = true;
                    else if (key.Equals("Dependencies", StringComparison.OrdinalIgnoreCase))
                        inDependencies = true;
                }

                continue;
            }

            if (inInstallers)
            {
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    if (installerItemIndent < 0 || indent <= installerItemIndent)
                    {
                        installerItemIndent = indent;
                        FlushPendingPackageDep();
                        FlushInstaller();
                        currentDepSection = null;

                        string firstField = trimmed[2..].Trim();
                        if (TrySplitKeyValue(firstField, out string fk, out string fv))
                        {
                            if (fk.Equals("Architecture", StringComparison.OrdinalIgnoreCase))
                                currentArch = Unquote(fv);
                            else if (fk.Equals("InstallerType", StringComparison.OrdinalIgnoreCase))
                                currentType = Unquote(fv);
                            else if (fk.Equals("InstallerUrl", StringComparison.OrdinalIgnoreCase))
                                currentUrl = Unquote(fv);
                            else if (fk.Equals("InstallerSha256", StringComparison.OrdinalIgnoreCase))
                                currentSha256 = NormalizeSha256(Unquote(fv));
                        }

                        continue;
                    }

                    string afterDash = trimmed[2..].Trim();
                    if (TrySplitKeyValue(afterDash, out string k, out string v))
                    {
                        if (k.Equals("PackageIdentifier", StringComparison.OrdinalIgnoreCase) && currentDepSection == "PackageDependencies")
                        {
                            FlushPendingPackageDep();
                            pendingPackageDepId = Unquote(v);
                        }
                    }
                    else if (currentDepSection is not null)
                    {
                        string itemVal = Unquote(afterDash);
                        if (!string.IsNullOrWhiteSpace(itemVal))
                            AddSimpleDependency(dependencies, currentDepSection, itemVal);
                    }

                    continue;
                }

                if (TrySplitKeyValue(trimmed, out string ik, out string iv))
                {
                    if (ik.Equals("Dependencies", StringComparison.OrdinalIgnoreCase))
                    {
                        inDependencies = true;
                        currentDepSection = null;
                    }
                    else if (ik.Equals("WindowsFeatures", StringComparison.OrdinalIgnoreCase) ||
                             ik.Equals("WindowsLibraries", StringComparison.OrdinalIgnoreCase) ||
                             ik.Equals("PackageDependencies", StringComparison.OrdinalIgnoreCase) ||
                             ik.Equals("ExternalDependencies", StringComparison.OrdinalIgnoreCase))
                    {
                        FlushPendingPackageDep();
                        currentDepSection = ik;
                    }
                    else if (ik.Equals("PackageIdentifier", StringComparison.OrdinalIgnoreCase) && currentDepSection == "PackageDependencies")
                    {
                        FlushPendingPackageDep();
                        pendingPackageDepId = Unquote(iv);
                    }
                    else if (ik.Equals("MinimumVersion", StringComparison.OrdinalIgnoreCase) && pendingPackageDepId is not null)
                    {
                        string minVer = Unquote(iv);
                        dependencies.Add(new PackageDependencyRecord(PackageDependencyKind.Package, pendingPackageDepId, minVer));
                        pendingPackageDepId = null;
                    }
                    else if (ik.Equals("Architecture", StringComparison.OrdinalIgnoreCase))
                        currentArch = Unquote(iv);
                    else if (ik.Equals("InstallerType", StringComparison.OrdinalIgnoreCase))
                        currentType = Unquote(iv);
                    else if (ik.Equals("InstallerUrl", StringComparison.OrdinalIgnoreCase))
                        currentUrl = Unquote(iv);
                    else if (ik.Equals("InstallerSha256", StringComparison.OrdinalIgnoreCase))
                        currentSha256 = NormalizeSha256(Unquote(iv));
                }
            }
            else if (inDependencies)
            {
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    string afterDash = trimmed[2..].Trim();
                    if (TrySplitKeyValue(afterDash, out string dk, out string dv))
                    {
                        if (dk.Equals("PackageIdentifier", StringComparison.OrdinalIgnoreCase))
                        {
                            FlushPendingPackageDep();
                            pendingPackageDepId = Unquote(dv);
                        }
                    }
                    else if (currentDepSection is not null)
                    {
                        string itemVal = Unquote(afterDash);
                        if (!string.IsNullOrWhiteSpace(itemVal))
                            AddSimpleDependency(dependencies, currentDepSection, itemVal);
                    }
                }
                else if (TrySplitKeyValue(trimmed, out string dk, out string dv))
                {
                    if (dk.Equals("WindowsFeatures", StringComparison.OrdinalIgnoreCase) ||
                        dk.Equals("WindowsLibraries", StringComparison.OrdinalIgnoreCase) ||
                        dk.Equals("PackageDependencies", StringComparison.OrdinalIgnoreCase) ||
                        dk.Equals("ExternalDependencies", StringComparison.OrdinalIgnoreCase))
                    {
                        FlushPendingPackageDep();
                        currentDepSection = dk;
                    }
                    else if (dk.Equals("MinimumVersion", StringComparison.OrdinalIgnoreCase) && pendingPackageDepId is not null)
                    {
                        dependencies.Add(new PackageDependencyRecord(PackageDependencyKind.Package, pendingPackageDepId, Unquote(dv)));
                        pendingPackageDepId = null;
                    }
                }
            }
        }

        FlushPendingPackageDep();
        FlushInstaller();

        return new ParsedYamlManifest(rootInstallerType, minimumOsVersion, installers, dependencies);
    }

    private static ParsedYamlInstaller? MatchInstallerBlock(
        ParsedYamlManifest manifest,
        string requestedArchitecture,
        string downloadedFileName,
        string? requestedInstallerType)
    {
        if (manifest.Installers.Count == 0)
            return null;

        string ext = Path.GetExtension(downloadedFileName);
        var archMatches = manifest.Installers
            .Where(i => string.Equals(i.Architecture, requestedArchitecture, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(i.Architecture, "neutral", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (archMatches.Length == 0)
            archMatches = manifest.Installers.ToArray();

        if (archMatches.Length == 1)
            return archMatches[0];

        var urlFileMatch = archMatches.FirstOrDefault(i =>
            !string.IsNullOrWhiteSpace(i.InstallerUrl) &&
            Uri.UnescapeDataString(i.InstallerUrl).EndsWith("/" + downloadedFileName, StringComparison.OrdinalIgnoreCase));
        if (urlFileMatch is not null)
            return urlFileMatch;

        if (!string.IsNullOrWhiteSpace(ext))
        {
            var extMatches = archMatches.Where(i =>
                !string.IsNullOrWhiteSpace(i.InstallerUrl) &&
                i.InstallerUrl.EndsWith(ext, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (extMatches.Length == 1)
                return extMatches[0];
        }

        if (!string.IsNullOrWhiteSpace(requestedInstallerType))
        {
            var typeMatches = archMatches.Where(i =>
                string.Equals(i.InstallerType, requestedInstallerType, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (typeMatches.Length == 1)
                return typeMatches[0];
        }

        return archMatches[0];
    }

    private static void AddSimpleDependency(List<PackageDependencyRecord> list, string section, string value)
    {
        var kind = section switch
        {
            "WindowsFeatures" => PackageDependencyKind.WindowsFeature,
            "WindowsLibraries" => PackageDependencyKind.WindowsLibrary,
            "ExternalDependencies" => PackageDependencyKind.External,
            _ => PackageDependencyKind.Package
        };

        if (list.All(d => !(d.Kind == kind && string.Equals(d.Id, value, StringComparison.OrdinalIgnoreCase))))
        {
            list.Add(new PackageDependencyRecord(kind, value));
        }
    }

    private static bool TrySplitKeyValue(string line, out string key, out string value)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0)
        {
            key = "";
            value = "";
            return false;
        }

        key = line[..colon].Trim();
        value = line[(colon + 1)..].Trim();
        return true;
    }

    private static string Unquote(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed.StartsWith('"') && trimmed.EndsWith('"')) ||
             (trimmed.StartsWith('\'') && trimmed.EndsWith('\''))))
        {
            return trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    private static string? NormalizeSha256(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) && Sha256HexRegex().IsMatch(raw)
            ? raw.ToLowerInvariant()
            : null;

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256HexRegex();

    private static bool IndicatesAgreementOrAuthenticationRequired(string output) =>
        output.Contains("agreement", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("authentication", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("--accept-package-agreements", StringComparison.OrdinalIgnoreCase) ||
        output.Contains("--accept-source-agreements", StringComparison.OrdinalIgnoreCase);

    internal static string FormatArchitecture(PackageArchitecture architecture) =>
        architecture switch
        {
            PackageArchitecture.X64 => "x64",
            PackageArchitecture.X86 => "x86",
            PackageArchitecture.Arm64 => "arm64",
            _ => "neutral"
        };

    internal sealed record ParsedYamlInstaller(
        string? Architecture,
        string? InstallerType,
        string? InstallerUrl,
        string? Sha256);

    internal sealed record ParsedYamlManifest(
        string? RootInstallerType,
        string? MinimumOsVersion,
        IReadOnlyList<ParsedYamlInstaller> Installers,
        IReadOnlyList<PackageDependencyRecord> Dependencies);

    /// <summary>
    /// Distinguishes a missing alias (<see cref="FileNotFoundException"/>) from an access failure
    /// (<see cref="UnauthorizedAccessException"/>) and other I/O failures (<see cref="WinGetPathInaccessibleException"/>);
    /// <see cref="File.Exists(string)"/> would report all of them as "not found".
    /// </summary>
    internal static void EnsureWinGetExecutablePresent(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException("WinGet App Execution Alias was not found at the fixed per-user path.", ex);
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            throw new WinGetPathInaccessibleException(ex);
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            throw new FileNotFoundException("WinGet App Execution Alias path is a directory, not an executable.");
        }
    }

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorAccessDisabledByPolicy = 1260;

    /// <summary>
    /// Maps a <see cref="Win32Exception"/> from <see cref="Process.Start()"/> to a specific error code using
    /// <see cref="Win32Exception.NativeErrorCode"/>; the native code is preserved in <c>ExitCode</c>.
    /// </summary>
    internal static PackageDownloadAdapterResult ClassifyLaunchFailure(Win32Exception ex)
    {
        (string code, string message) = ex.NativeErrorCode switch
        {
            ErrorFileNotFound or ErrorPathNotFound =>
                ("WinGetNotFound", "WinGet App Execution Alias could not be started: file or path not found; install or repair App Installer for this user."),
            ErrorAccessDenied =>
                ("WinGetAccessDenied", "Starting the WinGet App Execution Alias was denied (ERROR_ACCESS_DENIED)."),
            ErrorAccessDisabledByPolicy =>
                ("WinGetBlockedByPolicy", "Starting the WinGet App Execution Alias is blocked by policy (ERROR_ACCESS_DISABLED_BY_POLICY, e.g. AppLocker/WDAC)."),
            _ => ("WinGetInvocationFailed", "Failed to launch winget download process.")
        };
        return new PackageDownloadAdapterResult(
            PackageDownloadStatus.Failed,
            [],
            ErrorCode: code,
            ErrorMessage: message,
            ExitCode: ex.NativeErrorCode);
    }

    internal sealed class WinGetPathInaccessibleException : IOException
    {
        public WinGetPathInaccessibleException(Exception inner)
            : base("The WinGet App Execution Alias path could not be inspected.", inner)
        {
            HResult = inner.HResult;
        }
    }

    private sealed class SystemWinGetProcessRunner : IWinGetProcessRunner
    {
        public async Task<WinGetProcessResult> RunAsync(
            WinGetProcessInvocation invocation,
            CancellationToken cancellationToken)
        {
            EnsureWinGetExecutablePresent(invocation.FileName);

            var startInfo = new ProcessStartInfo
            {
                FileName = invocation.FileName,
                WorkingDirectory = invocation.WorkingDirectory,
                UseShellExecute = invocation.UseShellExecute,
                CreateNoWindow = invocation.CreateNoWindow,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (string arg in invocation.ArgumentList)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                throw new InvalidOperationException("Failed to start winget process.");
            }

            try
            {
                var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                string stdout = await stdoutTask.ConfigureAwait(false);
                string stderr = await stderrTask.ConfigureAwait(false);
                return new WinGetProcessResult(process.ExitCode, stdout, stderr);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    if (!process.HasExited)
                        process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Best-effort termination of canceled download child process.
                }

                throw;
            }
        }
    }
}
