<#
.SYNOPSIS
    Operator-only helper for Milestone 040A.1 disposable-VM clean source
    packaging, package provenance/integrity verification, and returned TRX
    evidence analysis.

.DESCRIPTION
    STRICT SAFETY BOUNDARY:
      - This script NEVER executes Prepare-StagingSecurityVmFixture.ps1.
      - This script NEVER sets VM security opt-in environment variables.
      - This script NEVER runs Category=StagingSecurity or
        Category=StagingSecurityDiagnostic tests on the dev PC.
      - This script NEVER modifies docs/MILESTONE_040A1_SECURITY_EVIDENCE.json
        or historical packages under TestResults/m040a1-operator-package/.
      - This script NEVER enables deployment execution.

    Supported modes:
      - PreparePackage: Builds a self-consistent clean committed source package
        (schemaVersion 2) from an exact Git commit (default HEAD) covering the
        full transitive MSBuild <ProjectReference> closure of
        tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj
        plus root build configuration files and committed investigation docs.
        Outputs to a fresh TestResults directory and self-verifies the archive.
      - VerifyPackage: Validates a package directory, ZIP archive, or manifest
        against schemaVersion 2, exact Git revision provenance, full transitive
        dependency closure, protected Batch 2/3 hardening anchors, forbidden
        file/credential exclusions, and optional extracted-directory contents.
        Explicitly rejects legacy schemaVersion 1 partial overlays and stale
        commits. When -SkipGitCheck is used for standalone verification without
        Git, both -ExpectedCommit (40-hex SHA) and -ExpectedArchiveSha256
        (64-hex SHA-256) are mandatory external provenance anchors.
      - AnalyzeTrx: Parses returned VM .trx files per individual UnitTestResult,
        reports 10 Category=StagingSecurity acceptance cases, 2
        Category=StagingSecurityDiagnostic cases, and any preparation-only
        observations separately, and fails closed on missing/skipped/failed
        acceptance cases or SecurityBoundaryBlocked evidence. Does not require
        Git.
#>
[CmdletBinding()]
param(
    [ValidateSet('PreparePackage', 'VerifyPackage', 'AnalyzeTrx')]
    [string]$Mode = 'PreparePackage',

    [string]$SourceCommit,
    [string]$OutputDirectory,
    [string[]]$IncludeWorkingTreeFiles = @(),
    [string]$PackagePath,
    [string]$ExtractedDirectory,
    [string]$ExpectedCommit,
    [string]$ExpectedArchiveSha256,
    [switch]$SkipGitCheck,
    [string]$TrxDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot
$script:gitExecutablePath = $null
$entryProjectPath = 'tests/WinForge.Platform.Windows.Tests/WinForge.Platform.Windows.Tests.csproj'
$historicalOverlayDirName = 'm040a1-operator-package'
$maxManifestBytes = 16MB
$maxZipEntries = 2000
$maxZipEntryBytes = 16MB
$maxZipTotalBytes = 128MB
$maxZipCompressionRatio = 100.0

$rootBuildFiles = @(
    '.editorconfig',
    'Directory.Build.props',
    'NuGet.Config',
    'global.json'
)

$committedSupportDocs = @(
    'docs/MILESTONE_040A1_FAILURE_INVESTIGATION.md'
)

$protectedHardeningAnchorPaths = @(
    'src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicyProvider.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsTrustedSignerPolicySecurityInspector.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsSecureStagingFileSystem.cs',
    'src/WinForge.Platform.Windows/Apps/WindowsSecureDeploymentStagingProvider.cs'
)

$expectedAcceptanceTests = @(
    'RealFileIdentityAndSharing_ReadPinBlocksWritesDeletesAndRenames',
    'RealHardlinkAlias_IsDetectedThroughHandleMetadata',
    'RealUserWritableTemporaryRoot_IsRejectedWithoutRepair',
    'RealDirectoryGuard_SharingRequiresListAccessAndReleasesOnDispose',
    'RealProtectedCreationCopyRevalidationAndOwnedCleanup',
    'RestrictedCurrentUserToken_CannotWriteDeleteRenameOrReplaceProtectedDirectories',
    'RealSymlinkedStagingRoot_IsRejected',
    'SeparateStandardUserAccountAdversarialFixture_NotProvisioned',
    'IsolatedTrustedSignerPolicy_IndependentStandardUserCannotModifyOrRedirect',
    'IsolatedTrustedSignerPolicy_GenuineLinkedTokenCannotExploitOwnerRights'
)

$expectedDiagnosticTests = @(
    'DiagnosticDaclPositiveControl_MaskAB_IndependentStandardUser',
    'DiagnosticLinkedTokenQuery_CurrentSessionContext'
)

$forbiddenSegments = @(
    '.git', '.agents', '.codex', '.github', '.vs',
    'testresults', 'publish', 'dist', 'bin', 'obj',
    '.dotnet', '.dotnet-home', '.dotnet_cli',
    'packages', 'node_modules'
)

$forbiddenTopLevelDirs = @(
    'backups', 'logs'
)

$forbiddenExtensions = @(
    '.exe', '.msi', '.msix', '.msixbundle', '.appx', '.cab',
    '.dll', '.pdb', '.nupkg', '.zip', '.7z', '.tar', '.gz',
    '.pfx', '.p12', '.snk', '.key', '.pem', '.cer', '.crt', '.der', '.jks', '.kdbx',
    '.env', '.reg', '.bat', '.cmd', '.com', '.scr', '.vbs', '.js', '.wsf'
)

$forbiddenLeafPatterns = @(
    '^\.npmrc$', '^\.pypirc$', '^\.?netrc$', '^_netrc$',
    '^auth\.json$', '^settings\.json$', '^secrets\.json$',
    '^id_rsa(\..+)?$', '^id_ed25519(\..+)?$',
    'credential', 'password', '\.secret(\.|$)'
)

$secretContentPatterns = @(
    @{ Name = 'PrivateKeyBlock'; Regex = '-{5}BEGIN (RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-{5}' },
    @{ Name = 'AwsAccessKey';    Regex = '\bAKIA[0-9A-Z]{16}\b' },
    @{ Name = 'GitHubPat';       Regex = '\b(ghp_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{22,})\b' },
    @{ Name = 'SlackToken';      Regex = '\bxox[baprs]-[0-9A-Za-z-]{10,}\b' },
    @{ Name = 'PersonalUserSid'; Regex = '\bS-1-5-21-\d{6,}-\d{6,}-\d{6,}-\d+\b' }
)

function Get-Sha256HexFromBytes {
    param([Parameter(Mandatory)][AllowEmptyCollection()][byte[]]$Bytes)
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try {
        $hashBytes = $sha.ComputeHash($Bytes)
        return ([System.BitConverter]::ToString($hashBytes)).Replace('-', '').ToUpperInvariant()
    }
    finally {
        $sha.Dispose()
    }
}

function Get-Sha256HexFromFile {
    param([Parameter(Mandatory)][string]$FilePath)
    $sha = $null
    $stream = $null
    try {
        $sha = [System.Security.Cryptography.SHA256]::Create()
        $stream = [System.IO.File]::OpenRead($FilePath)
        $hashBytes = $sha.ComputeHash($stream)
        return ([System.BitConverter]::ToString($hashBytes)).Replace('-', '').ToUpperInvariant()
    }
    finally {
        if ($null -ne $stream) { $stream.Dispose() }
        if ($null -ne $sha) { $sha.Dispose() }
    }
}

function Assert-SafeGitRevisionRef {
    param(
        [Parameter(Mandatory)][string]$RefValue,
        [Parameter(Mandatory)][string]$ParameterName
    )
    $trimmed = $RefValue.Trim()
    if ([string]::IsNullOrEmpty($trimmed) -or $trimmed.StartsWith('-') -or $trimmed -notmatch '^[A-Za-z0-9._/^~@{}-]+$') {
        throw "Invalid Git revision reference for -$ParameterName (leading '-' or unsafe characters rejected): '$RefValue'"
    }
    return $trimmed
}

function Write-Utf8NoBomFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$Content
    )
    $enc = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Content, $enc)
}

function Format-WindowsCommandArg {
    param([Parameter(Mandatory)][AllowEmptyString()][string]$Arg)
    if ($Arg.Length -gt 0 -and $Arg -notmatch '[\s"]') {
        return $Arg
    }
    $escaped = $Arg -replace '(\\*)"', '$1$1\"'
    $escaped = $escaped -replace '(\\+)$', '$1$1'
    return '"' + $escaped + '"'
}

function Resolve-GitExecutable {
    if (-not [string]::IsNullOrWhiteSpace($script:gitExecutablePath)) {
        return $script:gitExecutablePath
    }
    $cmd = Get-Command git.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $cmd -or [string]::IsNullOrWhiteSpace($cmd.Source)) {
        throw 'git.exe is required for repository-backed provenance operations (PreparePackage or VerifyPackage without -SkipGitCheck), but git.exe was not found on PATH.'
    }
    $script:gitExecutablePath = $cmd.Source
    return $script:gitExecutablePath
}

function Invoke-GitRawBytes {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string[]]$Arguments
    )
    $gitExe = Resolve-GitExecutable
    $allArgs = @('-C', $RepositoryRoot) + $Arguments
    $argString = (@($allArgs | ForEach-Object { Format-WindowsCommandArg -Arg $_ })) -join ' '

    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $gitExe
    $psi.Arguments = $argString
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi
    $ms = New-Object System.IO.MemoryStream
    try {
        if (-not $proc.Start()) {
            throw "Failed to start git process for: $argString"
        }
        $stderrTask = $proc.StandardError.ReadToEndAsync()
        $proc.StandardOutput.BaseStream.CopyTo($ms)
        $proc.WaitForExit()
        $stderrText = $stderrTask.GetAwaiter().GetResult()
        if ($proc.ExitCode -ne 0) {
            throw "git $($Arguments[0]) failed with exit code $($proc.ExitCode): $($stderrText.Trim())"
        }
        return ,$ms.ToArray()
    }
    finally {
        $ms.Dispose()
        $proc.Dispose()
    }
}

function Invoke-GitUtf8Text {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string[]]$Arguments
    )
    $bytes = Invoke-GitRawBytes -RepositoryRoot $RepositoryRoot -Arguments $Arguments
    return [System.Text.Encoding]::UTF8.GetString($bytes)
}

function Get-JsonPropertyValue {
    param(
        [AllowNull()]$Object,
        [Parameter(Mandatory)][string]$PropertyName
    )
    if ($null -eq $Object -or $Object -isnot [pscustomobject]) { return $null }
    $prop = $Object.PSObject.Properties[$PropertyName]
    if ($null -eq $prop) { return $null }
    return $prop.Value
}

function Test-NonNegativeIntegerValue {
    param([AllowNull()]$Value)
    if ($null -eq $Value -or $Value -is [bool]) { return $false }
    if ($Value -is [byte] -or $Value -is [int16] -or $Value -is [int32] -or $Value -is [int64]) {
        return ([long]$Value -ge 0)
    }
    if ($Value -is [decimal]) {
        return ($Value -ge 0 -and [decimal]::Truncate($Value) -eq $Value -and $Value -le [decimal][long]::MaxValue)
    }
    return $false
}

function Test-AllowedWorkingTreeRelativePath {
    param([Parameter(Mandatory)][string]$RelativePath)
    return (
        ($RelativePath.StartsWith('docs/', [System.StringComparison]::OrdinalIgnoreCase) -and $RelativePath.EndsWith('.md', [System.StringComparison]::OrdinalIgnoreCase)) -or
        ($RelativePath.StartsWith('scripts/', [System.StringComparison]::OrdinalIgnoreCase) -and $RelativePath.EndsWith('.ps1', [System.StringComparison]::OrdinalIgnoreCase))
    )
}

function Test-SafePackageRelativePath {
    param(
        [Parameter(Mandatory)][string]$RelativePath,
        [switch]$AllowManifestRoot
    )
    if ([string]::IsNullOrWhiteSpace($RelativePath)) {
        return 'Path is empty.'
    }
    if ($RelativePath.Contains('\')) {
        return "Path contains backslash: $RelativePath"
    }
    if ($RelativePath.StartsWith('/') -or $RelativePath.EndsWith('/')) {
        return "Path must be relative without leading/trailing slash: $RelativePath"
    }
    if ($RelativePath.Contains(':') -or $RelativePath -match '[\x00-\x1F]') {
        return "Path contains forbidden characters or drive/ADS colon: $RelativePath"
    }
    if ($AllowManifestRoot -and $RelativePath -eq 'package-manifest.json') {
        return $null
    }

    $segments = $RelativePath.Split('/')
    if ($segments.Length -gt 1 -and ($forbiddenTopLevelDirs -contains $segments[0].ToLowerInvariant())) {
        return "Path enters forbidden top-level runtime directory '$($segments[0])': $RelativePath"
    }
    foreach ($seg in $segments) {
        if ([string]::IsNullOrEmpty($seg) -or $seg -eq '.' -or $seg -eq '..') {
            return "Path contains traversal or empty segment: $RelativePath"
        }
        if ($forbiddenSegments -contains $seg.ToLowerInvariant()) {
            return "Path enters forbidden directory '$seg': $RelativePath"
        }
    }

    $leaf = $segments[$segments.Length - 1]
    $leafLower = $leaf.ToLowerInvariant()
    $ext = [System.IO.Path]::GetExtension($leafLower)
    if (-not [string]::IsNullOrEmpty($ext) -and ($forbiddenExtensions -contains $ext)) {
        return "Path has forbidden extension '$ext': $RelativePath"
    }
    foreach ($pat in $forbiddenLeafPatterns) {
        if ($leafLower -match $pat) {
            return "Filename matches forbidden sensitive/credential pattern '$pat': $RelativePath"
        }
    }
    return $null
}

function Test-BufferForSensitiveData {
    param(
        [Parameter(Mandatory)][string]$RelativePath,
        [Parameter(Mandatory)][AllowEmptyCollection()][byte[]]$Bytes
    )
    if ($Bytes.Length -eq 0) { return ,([string[]]@()) }
    $text = $null
    if ($Bytes.Length -ge 2 -and $Bytes[0] -eq 0xFF -and $Bytes[1] -eq 0xFE) {
        $text = [System.Text.Encoding]::Unicode.GetString($Bytes, 2, $Bytes.Length - 2)
    }
    elseif ($Bytes.Length -ge 2 -and $Bytes[0] -eq 0xFE -and $Bytes[1] -eq 0xFF) {
        $text = [System.Text.Encoding]::BigEndianUnicode.GetString($Bytes, 2, $Bytes.Length - 2)
    }
    elseif ([Array]::IndexOf($Bytes, [byte]0) -ge 0) {
        # Skip genuine binary files without UTF-16 BOM
        return ,([string[]]@())
    }
    else {
        $text = [System.Text.Encoding]::UTF8.GetString($Bytes)
    }
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($pat in $secretContentPatterns) {
        if ($text -match $pat.Regex) {
            if ($pat.Name -eq 'PersonalUserSid' -and $RelativePath.StartsWith('tests/', [System.StringComparison]::OrdinalIgnoreCase)) {
                continue
            }
            $hits.Add("$($pat.Name) in $RelativePath")
        }
    }
    return ,$hits.ToArray()
}

function Read-SafeXmlFromBytes {
    param(
        [Parameter(Mandatory)][byte[]]$Bytes,
        [int]$MaxCharacters = 2097152
    )
    $xmlSettings = New-Object System.Xml.XmlReaderSettings
    $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $xmlSettings.XmlResolver = $null
    $xmlSettings.MaxCharactersInDocument = $MaxCharacters

    $doc = New-Object System.Xml.XmlDocument
    $doc.XmlResolver = $null
    $ms = New-Object System.IO.MemoryStream(, $Bytes)
    try {
        $reader = [System.Xml.XmlReader]::Create($ms, $xmlSettings)
        try {
            $doc.Load($reader)
        }
        finally {
            $reader.Dispose()
        }
    }
    finally {
        $ms.Dispose()
    }
    return $doc
}

function Resolve-NormalizedRelativePath {
    param(
        [Parameter(Mandatory)][string]$BaseDir,
        [Parameter(Mandatory)][string]$RelativeTarget
    )
    $normTarget = ($RelativeTarget -replace '\\', '/').Trim()
    $combined = if ([string]::IsNullOrEmpty($BaseDir)) { $normTarget } else { "$BaseDir/$normTarget" }
    $stack = New-Object System.Collections.Generic.List[string]
    foreach ($part in $combined.Split('/')) {
        if ([string]::IsNullOrEmpty($part) -or $part -eq '.') { continue }
        if ($part -eq '..') {
            if ($stack.Count -eq 0) {
                throw "Relative path escapes repository root: $RelativeTarget (from $BaseDir)"
            }
            $stack.RemoveAt($stack.Count - 1)
        }
        else {
            $stack.Add($part)
        }
    }
    return ($stack -join '/')
}

function Get-ProjectReferencesFromCsprojBytes {
    param(
        [Parameter(Mandatory)][string]$CsprojPath,
        [Parameter(Mandatory)][byte[]]$Bytes
    )
    $doc = Read-SafeXmlFromBytes -Bytes $Bytes
    $dir = if ($CsprojPath.Contains('/')) { $CsprojPath.Substring(0, $CsprojPath.LastIndexOf('/')) } else { '' }
    $refs = New-Object System.Collections.Generic.List[string]
    foreach ($node in $doc.SelectNodes("//*[local-name()='ProjectReference']")) {
        $inc = $node.GetAttribute('Include')
        if ([string]::IsNullOrWhiteSpace($inc)) { continue }
        $resolved = Resolve-NormalizedRelativePath -BaseDir $dir -RelativeTarget $inc
        $refs.Add($resolved)
    }
    foreach ($imp in $doc.SelectNodes("//*[local-name()='Import']")) {
        $impProj = $imp.GetAttribute('Project')
        if (-not [string]::IsNullOrWhiteSpace($impProj) -and -not $impProj.StartsWith('$(')) {
            throw "Unexpected static <Import Project='$impProj'> in $CsprojPath; update closure logic before packaging."
        }
    }
    return @($refs | Sort-Object -Unique)
}

function Resolve-CommittedClosure {
    param(
        [Parameter(Mandatory)][string]$RepositoryRoot,
        [Parameter(Mandatory)][string]$CommitSha,
        [Parameter(Mandatory)][string]$EntryProject
    )
    # Build complete tracked file -> git blob OID table at $CommitSha
    $treeBytes = Invoke-GitRawBytes -RepositoryRoot $RepositoryRoot -Arguments @('ls-tree', '-r', '-z', $CommitSha)
    $treeText = [System.Text.Encoding]::UTF8.GetString($treeBytes)
    $trackedBlobs = @{}
    foreach ($record in $treeText.Split([char]0)) {
        if ([string]::IsNullOrEmpty($record)) { continue }
        $tabIdx = $record.IndexOf([char]9)
        if ($tabIdx -lt 0) { continue }
        $meta = $record.Substring(0, $tabIdx).Split(' ')
        $relPath = $record.Substring($tabIdx + 1)
        if ($meta.Length -ge 3 -and $meta[1] -eq 'blob') {
            $trackedBlobs[$relPath] = $meta[2]
        }
    }

    if (-not $trackedBlobs.ContainsKey($EntryProject)) {
        throw "Entry project '$EntryProject' does not exist at commit $CommitSha."
    }

    # Verify no unexpected Directory.Build.* / Directory.Packages.* / NuGet.Config / global.json files are missed
    $discoveredBuildConfigs = @($trackedBlobs.Keys | Where-Object {
        $_ -match '(^|/)(Directory\.Build\.(props|targets)|Directory\.Packages\.props|global\.json|NuGet\.Config|\.editorconfig)$'
    } | Sort-Object)
    foreach ($cfg in $discoveredBuildConfigs) {
        if ($rootBuildFiles -notcontains $cfg) {
            throw "Unexpected build configuration file '$cfg' in commit $CommitSha not accounted for in rootBuildFiles."
        }
    }

    # Recursively resolve transitive <ProjectReference> graph from committed csproj blobs
    $visitedProjects = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $queue = New-Object 'System.Collections.Generic.Queue[string]'
    $queue.Enqueue($EntryProject)
    [void]$visitedProjects.Add($EntryProject)

    while ($queue.Count -gt 0) {
        $currentProj = $queue.Dequeue()
        if (-not $trackedBlobs.ContainsKey($currentProj)) {
            throw "Referenced project '$currentProj' does not exist at commit $CommitSha."
        }
        $projBytes = Invoke-GitRawBytes -RepositoryRoot $RepositoryRoot -Arguments @('show', "${CommitSha}:${currentProj}")
        $childRefs = Get-ProjectReferencesFromCsprojBytes -CsprojPath $currentProj -Bytes $projBytes
        foreach ($child in $childRefs) {
            if (-not $visitedProjects.Contains($child)) {
                [void]$visitedProjects.Add($child)
                $queue.Enqueue($child)
            }
        }
    }

    $sortedProjects = @($visitedProjects | Sort-Object)
    $projectDirs = @($sortedProjects | ForEach-Object {
        $idx = $_.LastIndexOf('/')
        if ($idx -lt 0) { '' } else { $_.Substring(0, $idx) + '/' }
    } | Sort-Object -Unique)

    $closurePaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    foreach ($rf in $rootBuildFiles) {
        if (-not $trackedBlobs.ContainsKey($rf)) {
            throw "Required root build file '$rf' is missing at commit $CommitSha."
        }
        [void]$closurePaths.Add($rf)
    }
    foreach ($docPath in $committedSupportDocs) {
        if (-not $trackedBlobs.ContainsKey($docPath)) {
            throw "Required support doc '$docPath' is missing at commit $CommitSha."
        }
        [void]$closurePaths.Add($docPath)
    }
    foreach ($tracked in $trackedBlobs.Keys) {
        foreach ($pDir in $projectDirs) {
            if ($tracked.StartsWith($pDir, [System.StringComparison]::OrdinalIgnoreCase)) {
                [void]$closurePaths.Add($tracked)
                break
            }
        }
    }

    return [pscustomobject]@{
        Projects     = $sortedProjects
        ProjectDirs  = $projectDirs
        Paths        = @($closurePaths | Sort-Object)
        TrackedBlobs = $trackedBlobs
    }
}

function Get-WorkingTreeStatusEntries {
    param([Parameter(Mandatory)][string]$RepositoryRoot)
    $raw = Invoke-GitRawBytes -RepositoryRoot $RepositoryRoot -Arguments @('status', '--porcelain=v1', '-uall', '-z')
    $text = [System.Text.Encoding]::UTF8.GetString($raw)
    $entries = New-Object System.Collections.Generic.List[object]
    $parts = $text.Split([char]0)
    $i = 0
    while ($i -lt $parts.Length) {
        $rec = $parts[$i]
        $i++
        if ([string]::IsNullOrEmpty($rec) -or $rec.Length -lt 4) { continue }
        $code = $rec.Substring(0, 2)
        $path = $rec.Substring(3)
        $entries.Add([pscustomobject]@{
            Code = $code
            Path = ($path -replace '\\', '/')
        })
        # Renamed/copied porcelain -z records emit a second NUL-terminated original path; record both so closure renames are detected
        if ($code[0] -eq 'R' -or $code[0] -eq 'C' -or $code[1] -eq 'R' -or $code[1] -eq 'C') {
            if ($i -lt $parts.Length -and -not [string]::IsNullOrEmpty($parts[$i])) {
                $entries.Add([pscustomobject]@{
                    Code = $code
                    Path = ($parts[$i] -replace '\\', '/')
                })
            }
            $i++
        }
    }
    return ,$entries.ToArray()
}

function Test-SecurityContentInvariants {
    param(
        [Parameter(Mandatory)][hashtable]$FileBytesByPath
    )
    $errors = New-Object System.Collections.Generic.List[string]

    $modelsPath = 'src/WinForge.Core/Apps/SecureDeploymentStagingModels.cs'
    if (-not $FileBytesByPath.ContainsKey($modelsPath)) {
        $errors.Add("Missing required security model file: $modelsPath")
    }
    else {
        $modelsText = [System.Text.Encoding]::UTF8.GetString($FileBytesByPath[$modelsPath])
        if ($modelsText -notmatch 'IsDeploymentAuthorized\s*=>\s*false') {
            $errors.Add("Deployment gate invariant failed in $modelsPath (expected 'IsDeploymentAuthorized => false').")
        }
    }

    $testsPath = 'tests/WinForge.Platform.Windows.Tests/WindowsSecureStagingSecurityIntegrationTests.cs'
    if (-not $FileBytesByPath.ContainsKey($testsPath)) {
        $errors.Add("Missing required staging security test file: $testsPath")
    }
    else {
        $testsText = [System.Text.Encoding]::UTF8.GetString($FileBytesByPath[$testsPath])
        $accTraitCount = ([regex]::Matches($testsText, '\[Trait\("Category",\s*"StagingSecurity"\)\]')).Count
        $diagTraitCount = ([regex]::Matches($testsText, '\[Trait\("Category",\s*"StagingSecurityDiagnostic"\)\]')).Count
        if ($accTraitCount -ne $expectedAcceptanceTests.Count) {
            $errors.Add("Expected $($expectedAcceptanceTests.Count) Category=StagingSecurity attributes, observed $accTraitCount.")
        }
        if ($diagTraitCount -ne $expectedDiagnosticTests.Count) {
            $errors.Add("Expected $($expectedDiagnosticTests.Count) Category=StagingSecurityDiagnostic attributes, observed $diagTraitCount.")
        }
        foreach ($method in $expectedAcceptanceTests) {
            if ($testsText -notmatch ("\b" + [regex]::Escape($method) + "\s*\(")) {
                $errors.Add("Missing expected StagingSecurity test method: $method")
            }
        }
        foreach ($method in $expectedDiagnosticTests) {
            if ($testsText -notmatch ("\b" + [regex]::Escape($method) + "\s*\(")) {
                $errors.Add("Missing expected StagingSecurityDiagnostic test method: $method")
            }
        }
    }

    foreach ($anchor in $protectedHardeningAnchorPaths) {
        if (-not $FileBytesByPath.ContainsKey($anchor)) {
            $errors.Add("Missing protected hardening anchor file: $anchor")
        }
    }

    return ,$errors.ToArray()
}

function ConvertFrom-ManifestJsonBytes {
    param(
        [AllowNull()][AllowEmptyCollection()][byte[]]$Bytes,
        [Parameter(Mandatory)][string]$Label
    )
    if ($null -eq $Bytes -or $Bytes.Length -eq 0) {
        return [pscustomobject]@{
            Valid    = $false
            IsEmpty  = $true
            Manifest = $null
            Error    = "Manifest JSON is empty (0 bytes) ($Label)."
        }
    }
    $text = [System.Text.Encoding]::UTF8.GetString($Bytes)
    if ([string]::IsNullOrWhiteSpace($text)) {
        return [pscustomobject]@{
            Valid    = $false
            IsEmpty  = $true
            Manifest = $null
            Error    = "Manifest JSON is empty or whitespace ($Label)."
        }
    }
    try {
        $parsed = $text | ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $parsed) {
            return [pscustomobject]@{
                Valid    = $false
                IsEmpty  = $false
                Manifest = $null
                Error    = "Manifest JSON evaluated to null ($Label)."
            }
        }
        if ($parsed -isnot [pscustomobject]) {
            return [pscustomobject]@{
                Valid    = $false
                IsEmpty  = $false
                Manifest = $null
                Error    = "Manifest JSON root must be a JSON object ($Label)."
            }
        }
        return [pscustomobject]@{
            Valid    = $true
            IsEmpty  = $false
            Manifest = $parsed
            Error    = $null
        }
    }
    catch {
        return [pscustomobject]@{
            Valid    = $false
            IsEmpty  = $false
            Manifest = $null
            Error    = "Manifest JSON is invalid ($Label): $($_.Exception.Message)"
        }
    }
}

function Invoke-VerifyPackageCore {
    param(
        [Parameter(Mandatory)][string]$TargetPath,
        [string]$ExtractedDir,
        [string]$ExpectedSha,
        [string]$ExpectedZipSha256,
        [switch]$NoGit
    )
    $failures = New-Object System.Collections.Generic.List[string]
    $resolvedTarget = if ([System.IO.Path]::IsPathRooted($TargetPath)) { $TargetPath } else { Join-Path $repoRoot $TargetPath }
    if (-not (Test-Path -LiteralPath $resolvedTarget)) {
        throw "Package path not found: $resolvedTarget"
    }

    # Validate external provenance parameters up front (fail closed before trusting any archive contents)
    $normalizedExpectedZipSha = $null
    if (-not [string]::IsNullOrWhiteSpace($ExpectedZipSha256)) {
        $trimmedZipSha = $ExpectedZipSha256.Trim().ToUpperInvariant()
        if ($trimmedZipSha -notmatch '^[0-9A-F]{64}$') {
            $failures.Add("Invalid -ExpectedArchiveSha256 (must be a 64-character hexadecimal SHA-256): '$ExpectedZipSha256'")
        }
        else {
            $normalizedExpectedZipSha = $trimmedZipSha
        }
    }

    if ($NoGit) {
        if ([string]::IsNullOrWhiteSpace($ExpectedSha)) {
            $failures.Add('Standalone verification (-SkipGitCheck) requires an independently supplied -ExpectedCommit (40-character hexadecimal Git commit SHA). An internally consistent manifest alone is not independent provenance.')
        }
        elseif ($ExpectedSha.Trim() -notmatch '^[0-9a-fA-F]{40}$') {
            $failures.Add("Standalone verification (-SkipGitCheck) requires a full 40-character hexadecimal -ExpectedCommit SHA (observed '$ExpectedSha').")
        }
        if ([string]::IsNullOrWhiteSpace($ExpectedZipSha256)) {
            $failures.Add('Standalone verification (-SkipGitCheck) requires an independently supplied -ExpectedArchiveSha256 (64-character hexadecimal archive SHA-256).')
        }
    }

    $zipPath = $null
    $externalManifestPath = $null
    $item = Get-Item -LiteralPath $resolvedTarget -Force
    if ($item.PSIsContainer) {
        $legacyManifest = Join-Path $resolvedTarget 'overlay-manifest.json'
        $v2Manifest = Join-Path $resolvedTarget 'package-manifest.json'
        $v2Zip = Join-Path $resolvedTarget 'm040a1-vm-source-package.zip'
        $legacyZip = Join-Path $resolvedTarget 'm040a1-vm-overlay.zip'

        if ((Test-Path -LiteralPath $legacyManifest) -and -not (Test-Path -LiteralPath $v2Manifest)) {
            $externalManifestPath = $legacyManifest
            if (Test-Path -LiteralPath $legacyZip) { $zipPath = $legacyZip }
        }
        else {
            if (Test-Path -LiteralPath $v2Manifest) { $externalManifestPath = $v2Manifest }
            if (Test-Path -LiteralPath $v2Zip) { $zipPath = $v2Zip }
        }
    }
    elseif ($resolvedTarget.EndsWith('.zip', [System.StringComparison]::OrdinalIgnoreCase)) {
        $zipPath = $resolvedTarget
        $siblingManifest = Join-Path (Split-Path -Parent $resolvedTarget) 'package-manifest.json'
        if (Test-Path -LiteralPath $siblingManifest) { $externalManifestPath = $siblingManifest }
    }
    elseif ($resolvedTarget.EndsWith('.json', [System.StringComparison]::OrdinalIgnoreCase)) {
        $externalManifestPath = $resolvedTarget
        $siblingZip = Join-Path (Split-Path -Parent $resolvedTarget) 'm040a1-vm-source-package.zip'
        if (Test-Path -LiteralPath $siblingZip) { $zipPath = $siblingZip }
    }
    else {
        throw "Unsupported package path (expected directory, .zip, or .json): $resolvedTarget"
    }

    $manifestSourceLabel = $null
    $verifiedManifestSha = $null
    $actualZipSha = $null
    $zipEntriesBytes = @{}
    $hasEmbeddedManifestEntry = $false
    $hasLegacyOverlayManifestEntry = $false
    $zipEmbeddedManifestBytes = $null
    $zipDirectoryEntries = New-Object System.Collections.Generic.List[string]

    if ($zipPath) {
        $actualZipSha = Get-Sha256HexFromFile -FilePath $zipPath
        if ($normalizedExpectedZipSha -and ($actualZipSha -ne $normalizedExpectedZipSha)) {
            $failures.Add("Archive SHA-256 mismatch for '${zipPath}': expected=$normalizedExpectedZipSha, actual=$actualZipSha")
        }
        $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
        try {
            if ($archive.Entries.Count -gt $maxZipEntries) {
                $failures.Add("ZIP archive exceeds safety entry limit ($($archive.Entries.Count) > $maxZipEntries): $zipPath")
            }
            $seenCaseInsensitive = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
            [long]$totalUncompressedBytes = 0
            $readBuffer = New-Object byte[] 65536
            foreach ($entry in $archive.Entries) {
                # Reject Unix symlink (S_IFLNK = 0xA000) or Windows ReparsePoint (0x400) ZIP attributes
                $unixMode = (($entry.ExternalAttributes -shr 16) -band 0xF000)
                if ($unixMode -eq 0xA000) {
                    $failures.Add("ZIP entry has Unix symlink attribute (rejected): $($entry.FullName)")
                    continue
                }
                if (($entry.ExternalAttributes -band 0x400) -ne 0) {
                    $failures.Add("ZIP entry has Windows reparse-point attribute (rejected): $($entry.FullName)")
                    continue
                }

                if ($entry.FullName.EndsWith('/')) {
                    $zipDirectoryEntries.Add($entry.FullName)
                    $trimmedDir = $entry.FullName.TrimEnd('/')
                    if ([string]::IsNullOrWhiteSpace($trimmedDir) -or $trimmedDir.Contains('..') -or $trimmedDir.Contains('\') -or
                        $trimmedDir.StartsWith('/') -or $trimmedDir.Contains(':') -or ($trimmedDir -match '[\x00-\x1F]')) {
                        $failures.Add("Unsafe ZIP directory entry: $($entry.FullName)")
                    }
                    else {
                        foreach ($dSeg in $trimmedDir.Split('/')) {
                            if ([string]::IsNullOrEmpty($dSeg) -or $dSeg -eq '.' -or $dSeg -eq '..' -or ($forbiddenSegments -contains $dSeg.ToLowerInvariant())) {
                                $failures.Add("Unsafe or forbidden ZIP directory entry '$dSeg': $($entry.FullName)")
                                break
                            }
                        }
                    }
                    continue
                }
                if (-not $seenCaseInsensitive.Add($entry.FullName)) {
                    $failures.Add("Duplicate ZIP entry path (case-insensitive collision): $($entry.FullName)")
                    continue
                }

                $pathErr = Test-SafePackageRelativePath -RelativePath $entry.FullName -AllowManifestRoot
                if ($pathErr -and $entry.FullName -ne 'overlay-manifest.json') {
                    $failures.Add("Unsafe or forbidden ZIP entry: $pathErr")
                }

                if ($entry.Length -gt $maxZipEntryBytes) {
                    $failures.Add("ZIP entry exceeds declared per-file size limit ($($entry.Length) > $maxZipEntryBytes): $($entry.FullName)")
                    continue
                }

                # Bounded streaming decompression (prevents Zip-bomb memory exhaustion even if header length is spoofed)
                $entryStream = $entry.Open()
                $ms = New-Object System.IO.MemoryStream
                $entryOverflow = $false
                $entryBytes = $null
                try {
                    [long]$entryReadTotal = 0
                    while (($n = $entryStream.Read($readBuffer, 0, $readBuffer.Length)) -gt 0) {
                        $entryReadTotal += $n
                        $totalUncompressedBytes += $n
                        if ($entryReadTotal -gt $maxZipEntryBytes) {
                            $failures.Add("ZIP entry exceeded actual uncompressed size limit ($maxZipEntryBytes bytes): $($entry.FullName)")
                            $entryOverflow = $true
                            break
                        }
                        if ($totalUncompressedBytes -gt $maxZipTotalBytes) {
                            $failures.Add("ZIP archive exceeded total uncompressed size limit ($maxZipTotalBytes bytes).")
                            $entryOverflow = $true
                            break
                        }
                        $ms.Write($readBuffer, 0, $n)
                    }
                    if (-not $entryOverflow) {
                        $entryBytes = $ms.ToArray()
                    }
                }
                finally {
                    $ms.Dispose()
                    $entryStream.Dispose()
                }

                if ($entryOverflow -or $null -eq $entryBytes) {
                    if ($totalUncompressedBytes -gt $maxZipTotalBytes) { break }
                    continue
                }

                if ($entryBytes.Length -gt 65536 -and $entry.CompressedLength -gt 0) {
                    $ratio = [double]$entryBytes.Length / [double]$entry.CompressedLength
                    if ($ratio -gt $maxZipCompressionRatio) {
                        $failures.Add("ZIP entry exceeded compression ratio limit ($([Math]::Round($ratio, 1))x > ${maxZipCompressionRatio}x): $($entry.FullName)")
                        continue
                    }
                }

                if ($entry.FullName -eq 'package-manifest.json') {
                    $hasEmbeddedManifestEntry = $true
                    $zipEmbeddedManifestBytes = $entryBytes
                }
                elseif ($entry.FullName -eq 'overlay-manifest.json') {
                    $hasLegacyOverlayManifestEntry = $true
                    if (-not $hasEmbeddedManifestEntry) {
                        $zipEmbeddedManifestBytes = $entryBytes
                    }
                    $failures.Add("Legacy overlay-manifest.json detected inside ZIP '$zipPath'. Partial overlays are incompatible with current hardened baselines.")
                }
                else {
                    $zipEntriesBytes[$entry.FullName] = $entryBytes
                }
            }
        }
        finally {
            $archive.Dispose()
        }
    }
    elseif ($normalizedExpectedZipSha) {
        $failures.Add("No ZIP archive found to verify against -ExpectedArchiveSha256 ($normalizedExpectedZipSha).")
    }

    # Explicitly distinguish: missing embedded manifest, empty embedded manifest, invalid embedded manifest,
    # external/embedded mismatch, and valid matching manifests (fail closed on all invalid states).
    $extBytes = $null
    $extParseResult = $null
    $embParseResult = $null

    if ($zipPath -and -not $hasEmbeddedManifestEntry -and -not $hasLegacyOverlayManifestEntry) {
        $failures.Add("ZIP archive is missing embedded package-manifest.json: $zipPath")
    }

    if ($hasEmbeddedManifestEntry) {
        if ($null -eq $zipEmbeddedManifestBytes) {
            $failures.Add("Embedded ZIP package-manifest.json could not be read safely: ${zipPath}!package-manifest.json")
        }
        elseif ($zipEmbeddedManifestBytes.Length -eq 0) {
            $failures.Add("Embedded ZIP package-manifest.json is empty (0 bytes): ${zipPath}!package-manifest.json")
        }
        else {
            $embParseResult = ConvertFrom-ManifestJsonBytes -Bytes $zipEmbeddedManifestBytes -Label "${zipPath}!package-manifest.json"
            if (-not $embParseResult.Valid) {
                $failures.Add("Embedded ZIP manifest invalid: $($embParseResult.Error)")
            }
        }
    }
    elseif ($hasLegacyOverlayManifestEntry -and $null -ne $zipEmbeddedManifestBytes) {
        $embParseResult = ConvertFrom-ManifestJsonBytes -Bytes $zipEmbeddedManifestBytes -Label "${zipPath}!overlay-manifest.json"
        if (-not $embParseResult.Valid) {
            $failures.Add("Embedded legacy overlay manifest invalid: $($embParseResult.Error)")
        }
    }

    if ($externalManifestPath) {
        $extInfo = Get-Item -LiteralPath $externalManifestPath -Force
        if (($extInfo.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            $failures.Add("External manifest is a reparse point / symlink (rejected): $externalManifestPath")
        }
        elseif ($extInfo.Length -gt $maxManifestBytes) {
            $failures.Add("External manifest exceeds safety size limit ($($extInfo.Length) > $maxManifestBytes): $externalManifestPath")
        }
        else {
            $extBytes = [System.IO.File]::ReadAllBytes($externalManifestPath)
            $verifiedManifestSha = Get-Sha256HexFromBytes -Bytes $extBytes
            $manifestSourceLabel = $externalManifestPath
            $extParseResult = ConvertFrom-ManifestJsonBytes -Bytes $extBytes -Label $externalManifestPath
            if (-not $extParseResult.Valid) {
                $failures.Add("External manifest invalid: $($extParseResult.Error)")
            }
            if ($null -ne $zipEmbeddedManifestBytes) {
                $embHash = Get-Sha256HexFromBytes -Bytes $zipEmbeddedManifestBytes
                if ($verifiedManifestSha -ne $embHash) {
                    $failures.Add("External manifest SHA-256 ($verifiedManifestSha) does not match embedded ZIP package-manifest.json SHA-256 ($embHash).")
                }
            }
        }
    }
    elseif ($null -ne $zipEmbeddedManifestBytes) {
        $verifiedManifestSha = Get-Sha256HexFromBytes -Bytes $zipEmbeddedManifestBytes
        $manifestSourceLabel = if ($hasEmbeddedManifestEntry) { "${zipPath}!package-manifest.json" } else { "${zipPath}!overlay-manifest.json" }
    }
    elseif (-not $zipPath) {
        $failures.Add("No package-manifest.json found in target '$resolvedTarget'.")
    }

    $manifest = $null
    if ($null -ne $extParseResult -and $extParseResult.Valid) {
        $manifest = $extParseResult.Manifest
    }
    elseif ($null -eq $externalManifestPath -and $null -ne $embParseResult -and $embParseResult.Valid) {
        $manifest = $embParseResult.Manifest
    }

    # Resolve expected Git commit if Git verification is enabled
    $resolvedExpectedCommit = $null
    if (-not $NoGit) {
        if (-not [string]::IsNullOrWhiteSpace($ExpectedSha)) {
            $safeExpected = Assert-SafeGitRevisionRef -RefValue $ExpectedSha -ParameterName 'ExpectedCommit'
            $resolvedExpectedCommit = (Invoke-GitUtf8Text -RepositoryRoot $repoRoot -Arguments @('rev-parse', '--verify', "${safeExpected}^{commit}")).Trim()
        }
        else {
            $resolvedExpectedCommit = (Invoke-GitUtf8Text -RepositoryRoot $repoRoot -Arguments @('rev-parse', 'HEAD')).Trim()
        }
    }
    elseif (-not [string]::IsNullOrWhiteSpace($ExpectedSha) -and ($ExpectedSha.Trim() -match '^[0-9a-fA-F]{40}$')) {
        $resolvedExpectedCommit = $ExpectedSha.Trim().ToLowerInvariant()
    }

    if ($null -ne $manifest) {
        $schemaType = Get-JsonPropertyValue -Object $manifest -PropertyName 'schemaType'
        $schemaVersion = Get-JsonPropertyValue -Object $manifest -PropertyName 'schemaVersion'
        $packageType = Get-JsonPropertyValue -Object $manifest -PropertyName 'packageType'
        $sourceCommitVal = Get-JsonPropertyValue -Object $manifest -PropertyName 'sourceCommit'
        if ([string]::IsNullOrWhiteSpace($sourceCommitVal)) {
            $sourceCommitVal = Get-JsonPropertyValue -Object $manifest -PropertyName 'headCommit'
        }
        $deployExec = Get-JsonPropertyValue -Object $manifest -PropertyName 'deploymentExecution'
        $expAccCount = Get-JsonPropertyValue -Object $manifest -PropertyName 'expectedAcceptanceCaseCount'
        $expDiagCount = Get-JsonPropertyValue -Object $manifest -PropertyName 'expectedDiagnosticCaseCount'
        $manifestEntryProject = Get-JsonPropertyValue -Object $manifest -PropertyName 'entryProject'
        $rawManifestFiles = Get-JsonPropertyValue -Object $manifest -PropertyName 'files'
        $manifestFiles = @()
        if ($null -eq $rawManifestFiles -or $rawManifestFiles -isnot [System.Array]) {
            $failures.Add('Manifest property "files" must be a JSON array.')
        }
        else {
            $manifestFiles = @($rawManifestFiles)
        }

        if ($schemaType -eq 'WinForge.VmAcceptanceOverlayManifest' -or $schemaVersion -eq 1) {
            $failures.Add("REJECTED legacy partial overlay schema ('$schemaType' v$schemaVersion, commit '$sourceCommitVal'). Partial overlays are incompatible with current hardened baselines and can silently roll back Batch 2/3 security fixes.")
        }
        else {
            if ($schemaType -ne 'WinForge.VmAcceptanceSourcePackage') {
                $failures.Add("Unsupported schemaType '$schemaType' (expected 'WinForge.VmAcceptanceSourcePackage').")
            }
            if ($schemaVersion -ne 2) {
                $failures.Add("Unsupported schemaVersion '$schemaVersion' (expected 2).")
            }
            if ($packageType -ne 'CleanSourceBaseline') {
                $failures.Add("Unsupported packageType '$packageType' (expected 'CleanSourceBaseline').")
            }
            if ($manifestEntryProject -ne $entryProjectPath) {
                $failures.Add("Unexpected entryProject '$manifestEntryProject' (expected '$entryProjectPath').")
            }
            if ($expAccCount -ne $expectedAcceptanceTests.Count) {
                $failures.Add("expectedAcceptanceCaseCount is '$expAccCount' (expected $($expectedAcceptanceTests.Count)).")
            }
            if ($expDiagCount -ne $expectedDiagnosticTests.Count) {
                $failures.Add("expectedDiagnosticCaseCount is '$expDiagCount' (expected $($expectedDiagnosticTests.Count)).")
            }
            if ($zipDirectoryEntries.Count -gt 0) {
                $failures.Add("Clean schemaVersion 2 ZIP must not contain directory entries (found $($zipDirectoryEntries.Count): $($zipDirectoryEntries[0])).")
            }
        }

        if ($deployExec -ne 'Disabled') {
            $failures.Add("deploymentExecution must be 'Disabled' (observed '$deployExec').")
        }

        if ([string]::IsNullOrWhiteSpace($sourceCommitVal) -or $sourceCommitVal -notmatch '^[0-9a-fA-F]{40}$') {
            $failures.Add("Manifest missing valid 40-character sourceCommit SHA (observed '$sourceCommitVal').")
        }
        elseif ($resolvedExpectedCommit -and ($sourceCommitVal.ToLowerInvariant() -ne $resolvedExpectedCommit.ToLowerInvariant())) {
            $failures.Add("Stale or mismatched sourceCommit: package is from '$sourceCommitVal', expected '$resolvedExpectedCommit'.")
        }

        # Check manifest file list integrity
        $manifestMap = @{}
        $committedCount = 0
        $explicitWtCount = 0
        foreach ($entry in $manifestFiles) {
            if ($null -eq $entry -or $entry -isnot [pscustomobject]) {
                $failures.Add('Manifest "files" contains null or non-object entry.')
                continue
            }
            $p = Get-JsonPropertyValue -Object $entry -PropertyName 'path'
            $b = Get-JsonPropertyValue -Object $entry -PropertyName 'bytes'
            $h = Get-JsonPropertyValue -Object $entry -PropertyName 'sha256'
            $origin = Get-JsonPropertyValue -Object $entry -PropertyName 'sourceOrigin'

            if ($null -eq $p -or $p -isnot [string]) {
                $failures.Add('Manifest file entry missing string "path".')
                continue
            }
            $pathErr = Test-SafePackageRelativePath -RelativePath $p
            if ($pathErr) {
                $failures.Add("Manifest contains unsafe/forbidden path: $pathErr")
                continue
            }
            if ($manifestMap.ContainsKey($p)) {
                $failures.Add("Duplicate file entry in manifest: $p")
                continue
            }
            $entryValid = $true
            if ($null -eq $h -or $h -isnot [string] -or $h -notmatch '^[0-9A-Fa-f]{64}$') {
                $failures.Add("Invalid SHA-256 in manifest for $p")
                $entryValid = $false
            }
            if (-not (Test-NonNegativeIntegerValue -Value $b)) {
                $failures.Add("Invalid non-negative integer byte length in manifest for $p")
                $entryValid = $false
            }
            if ($schemaVersion -eq 2) {
                if ($origin -eq 'committed') {
                    $committedCount++
                }
                elseif ($origin -eq 'working-tree-explicit') {
                    $explicitWtCount++
                    if (-not (Test-AllowedWorkingTreeRelativePath -RelativePath $p)) {
                        $failures.Add("working-tree-explicit entry is forbidden outside docs/*.md or scripts/*.ps1: $p")
                    }
                }
                else {
                    $failures.Add("Invalid sourceOrigin '$origin' for $p (expected 'committed' or 'working-tree-explicit').")
                }
            }
            if ($entryValid) {
                $manifestMap[$p] = $entry
            }
        }

        # Verify provenanceSummary consistency for schema v2
        if ($schemaVersion -eq 2) {
            $prov = Get-JsonPropertyValue -Object $manifest -PropertyName 'provenanceSummary'
            if ($null -eq $prov -or $prov -isnot [pscustomobject]) {
                $failures.Add('Manifest missing valid provenanceSummary object.')
            }
            else {
                if ((Get-JsonPropertyValue -Object $prov -PropertyName 'committedFileCount') -ne $committedCount) {
                    $failures.Add("provenanceSummary.committedFileCount mismatch (actual $committedCount).")
                }
                if ((Get-JsonPropertyValue -Object $prov -PropertyName 'explicitWorkingTreeFileCount') -ne $explicitWtCount) {
                    $failures.Add("provenanceSummary.explicitWorkingTreeFileCount mismatch (actual $explicitWtCount).")
                }
                if ((Get-JsonPropertyValue -Object $prov -PropertyName 'totalFileCount') -ne $manifestFiles.Count) {
                    $failures.Add("provenanceSummary.totalFileCount mismatch (actual $($manifestFiles.Count)).")
                }
            }

            # Verify protectedHardeningAnchors match manifest file entries
            $rawAnchors = Get-JsonPropertyValue -Object $manifest -PropertyName 'protectedHardeningAnchors'
            $anchors = if ($null -ne $rawAnchors -and $rawAnchors -is [System.Array]) { @($rawAnchors | Where-Object { $_ -is [pscustomobject] }) } else { @() }
            if ($null -eq $rawAnchors -or $rawAnchors -isnot [System.Array]) {
                $failures.Add('Manifest missing valid protectedHardeningAnchors array.')
            }
            foreach ($reqAnchor in $protectedHardeningAnchorPaths) {
                $foundAnchor = @($anchors | Where-Object { (Get-JsonPropertyValue -Object $_ -PropertyName 'path') -eq $reqAnchor })
                if ($foundAnchor.Count -ne 1) {
                    $failures.Add("Manifest missing protectedHardeningAnchors entry for '$reqAnchor'.")
                }
                elseif ($manifestMap.ContainsKey($reqAnchor)) {
                    $mItem = $manifestMap[$reqAnchor]
                    $rawAHash = Get-JsonPropertyValue -Object $foundAnchor[0] -PropertyName 'sha256'
                    $rawMHash = Get-JsonPropertyValue -Object $mItem -PropertyName 'sha256'
                    if ($null -eq $rawAHash -or $rawAHash -isnot [string] -or $rawAHash -notmatch '^[0-9A-Fa-f]{64}$') {
                        $failures.Add("protectedHardeningAnchors missing valid sha256 for '$reqAnchor'.")
                    }
                    elseif ($rawAHash.ToUpperInvariant() -ne $rawMHash.ToUpperInvariant()) {
                        $failures.Add("protectedHardeningAnchors SHA-256 mismatch vs files[] for '$reqAnchor'.")
                    }
                }
            }
        }

        # Verify ZIP contents 1-to-1 against manifest when ZIP is present
        $zipVisitedProjects = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
        if ($zipPath) {
            foreach ($p in $manifestMap.Keys) {
                if (-not $zipEntriesBytes.ContainsKey($p)) {
                    $failures.Add("Manifest file missing from ZIP archive: $p")
                    continue
                }
                $zBytes = $zipEntriesBytes[$p]
                $expectedLen = [long](Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'bytes')
                $expectedHash = (Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'sha256').ToUpperInvariant()
                $actualHash = Get-Sha256HexFromBytes -Bytes $zBytes
                if ($zBytes.Length -ne $expectedLen) {
                    $failures.Add("ZIP byte-length mismatch for ${p}: manifest=$expectedLen, zip=$($zBytes.Length)")
                }
                if ($actualHash -ne $expectedHash) {
                    $failures.Add("ZIP SHA-256 mismatch for ${p}: manifest=$expectedHash, zip=$actualHash")
                }
                $secretHits = Test-BufferForSensitiveData -RelativePath $p -Bytes $zBytes
                foreach ($hit in $secretHits) {
                    $failures.Add("Sensitive data detected inside ZIP: $hit")
                }
            }
            foreach ($zp in $zipEntriesBytes.Keys) {
                if (-not $manifestMap.ContainsKey($zp)) {
                    $failures.Add("Unexpected file in ZIP archive not listed in manifest: $zp")
                }
            }

            # Verify transitive dependency closure directly from ZIP csproj bytes
            if ($zipEntriesBytes.ContainsKey($entryProjectPath)) {
                $zipQueue = New-Object 'System.Collections.Generic.Queue[string]'
                $zipQueue.Enqueue($entryProjectPath)
                [void]$zipVisitedProjects.Add($entryProjectPath)
                while ($zipQueue.Count -gt 0) {
                    $cur = $zipQueue.Dequeue()
                    if (-not $zipEntriesBytes.ContainsKey($cur)) {
                        $failures.Add("Transitive ProjectReference missing from ZIP: $cur")
                        continue
                    }
                    try {
                        $refs = Get-ProjectReferencesFromCsprojBytes -CsprojPath $cur -Bytes $zipEntriesBytes[$cur]
                        foreach ($r in $refs) {
                            if (-not $zipVisitedProjects.Contains($r)) {
                                [void]$zipVisitedProjects.Add($r)
                                $zipQueue.Enqueue($r)
                            }
                        }
                    }
                    catch {
                        $failures.Add("Failed parsing project file '$cur' in ZIP: $($_.Exception.Message)")
                    }
                }
                foreach ($rf in $rootBuildFiles) {
                    if (-not $zipEntriesBytes.ContainsKey($rf)) {
                        $failures.Add("Required root build file missing from ZIP: $rf")
                    }
                }
            }
            else {
                $failures.Add("Entry project '$entryProjectPath' missing from ZIP archive.")
            }

            # Even without Git (-SkipGitCheck), ensure all 'committed' entries belong strictly to rootBuildFiles, committedSupportDocs, or resolved project dirs, and forbid unapproved MSBuild props/targets/rsp
            if ($schemaVersion -eq 2 -and $zipVisitedProjects.Count -gt 0) {
                $zipProjectDirs = @($zipVisitedProjects | ForEach-Object {
                    $idx = $_.LastIndexOf('/')
                    if ($idx -lt 0) { '' } else { $_.Substring(0, $idx) + '/' }
                } | Sort-Object -Unique)
                foreach ($p in $manifestMap.Keys) {
                    $origin = Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'sourceOrigin'
                    if ($origin -eq 'committed') {
                        $inScope = ($rootBuildFiles -contains $p) -or ($committedSupportDocs -contains $p)
                        if (-not $inScope) {
                            foreach ($zDir in $zipProjectDirs) {
                                if ($p.StartsWith($zDir, [System.StringComparison]::OrdinalIgnoreCase)) {
                                    $inScope = $true
                                    break
                                }
                            }
                        }
                        if (-not $inScope) {
                            $failures.Add("Committed manifest entry lies outside resolved project/build closure: $p")
                        }
                        if (($p -match '\.(props|targets|rsp)$') -and ($rootBuildFiles -notcontains $p)) {
                            $failures.Add("Unexpected MSBuild build file inside package closure: $p")
                        }
                    }
                }
            }

            # Verify security invariants directly against ZIP content
            $invErrors = Test-SecurityContentInvariants -FileBytesByPath $zipEntriesBytes
            foreach ($ie in $invErrors) { $failures.Add($ie) }
        }
        else {
            $failures.Add("No ZIP archive found alongside manifest '$manifestSourceLabel'.")
        }

        # Verify against live Git commit (exact bijection for 'committed' entries: catches missing files, injected extra files, stale commits, and silent Batch 2/3 rollback)
        if (-not $NoGit -and $resolvedExpectedCommit) {
            $expectedClosure = Resolve-CommittedClosure -RepositoryRoot $repoRoot -CommitSha $resolvedExpectedCommit -EntryProject $entryProjectPath
            $expectedClosureSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
            foreach ($reqPath in $expectedClosure.Paths) {
                [void]$expectedClosureSet.Add($reqPath)
                if (-not $manifestMap.ContainsKey($reqPath)) {
                    $failures.Add("Required committed dependency missing from package for commit ${resolvedExpectedCommit}: $reqPath")
                    continue
                }
                $mEntry = $manifestMap[$reqPath]
                $mOrigin = Get-JsonPropertyValue -Object $mEntry -PropertyName 'sourceOrigin'
                if ($schemaVersion -eq 2 -and $mOrigin -ne 'committed') {
                    $failures.Add("Required committed closure file '$reqPath' must have sourceOrigin='committed' (observed '$mOrigin').")
                }
                $gitBytes = Invoke-GitRawBytes -RepositoryRoot $repoRoot -Arguments @('show', "${resolvedExpectedCommit}:${reqPath}")
                $gitHash = Get-Sha256HexFromBytes -Bytes $gitBytes
                $mHash = (Get-JsonPropertyValue -Object $mEntry -PropertyName 'sha256').ToUpperInvariant()
                if ($mHash -ne $gitHash) {
                    $rollbackNote = if ($protectedHardeningAnchorPaths -contains $reqPath) { ' [POTENTIAL SECURITY HARDENING ROLLBACK]' } else { '' }
                    $failures.Add("Source hash mismatch vs commit $resolvedExpectedCommit for ${reqPath}${rollbackNote}: package=$mHash, git=$gitHash")
                }
            }
            if ($schemaVersion -eq 2) {
                foreach ($p in $manifestMap.Keys) {
                    $mOrigin = Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'sourceOrigin'
                    if ($mOrigin -eq 'committed' -and -not $expectedClosureSet.Contains($p)) {
                        $failures.Add("Unexpected 'committed' file in manifest not part of commit ${resolvedExpectedCommit} dependency closure: $p")
                    }
                }
            }
        }

        # Verify extracted directory if supplied
        if (-not [string]::IsNullOrWhiteSpace($ExtractedDir)) {
            $resolvedExtract = if ([System.IO.Path]::IsPathRooted($ExtractedDir)) { $ExtractedDir } else { Join-Path $repoRoot $ExtractedDir }
            if (-not (Test-Path -LiteralPath $resolvedExtract)) {
                $failures.Add("Extracted directory not found: $resolvedExtract")
            }
            else {
                $extractRootItem = Get-Item -LiteralPath $resolvedExtract -Force
                if (($extractRootItem.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                    $failures.Add("Extracted directory is a reparse point / symlink (rejected): $resolvedExtract")
                }
                else {
                    $diskFiles = @{}
                    $dirStack = New-Object 'System.Collections.Generic.Stack[System.IO.DirectoryInfo]'
                    $dirStack.Push([System.IO.DirectoryInfo]$extractRootItem)
                    $rootPrefix = $extractRootItem.FullName.TrimEnd('\') + '\'
                    while ($dirStack.Count -gt 0) {
                        $curDir = $dirStack.Pop()
                        foreach ($subDir in $curDir.GetDirectories()) {
                            if (($subDir.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                                $failures.Add("Reparse point directory found inside extracted tree: $($subDir.FullName)")
                                continue
                            }
                            $dirStack.Push($subDir)
                        }
                        foreach ($f in $curDir.GetFiles()) {
                            if (($f.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                                $failures.Add("Reparse point file found inside extracted tree: $($f.FullName)")
                                continue
                            }
                            $relDisk = ($f.FullName.Substring($rootPrefix.Length) -replace '\\', '/')
                            $diskFiles[$relDisk] = $f
                        }
                    }

                    if ($schemaVersion -eq 2 -and $verifiedManifestSha) {
                        if (-not $diskFiles.ContainsKey('package-manifest.json')) {
                            $failures.Add('Extracted directory missing package-manifest.json.')
                        }
                        else {
                            $diskManifestSha = Get-Sha256HexFromFile -FilePath $diskFiles['package-manifest.json'].FullName
                            if ($diskManifestSha -ne $verifiedManifestSha) {
                                $failures.Add("Extracted package-manifest.json SHA-256 mismatch: expected=$verifiedManifestSha, disk=$diskManifestSha")
                            }
                        }
                    }

                    foreach ($p in $manifestMap.Keys) {
                        if (-not $diskFiles.ContainsKey($p)) {
                            $failures.Add("Extracted directory missing manifest file: $p")
                            continue
                        }
                        $fi = $diskFiles[$p]
                        $expectedLen = [long](Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'bytes')
                        $expectedHash = (Get-JsonPropertyValue -Object $manifestMap[$p] -PropertyName 'sha256').ToUpperInvariant()
                        if ($fi.Length -ne $expectedLen) {
                            $failures.Add("Extracted byte-length mismatch for ${p}: manifest=$expectedLen, disk=$($fi.Length)")
                        }
                        $diskHash = Get-Sha256HexFromFile -FilePath $fi.FullName
                        if ($diskHash -ne $expectedHash) {
                            $failures.Add("Extracted SHA-256 mismatch for ${p}: manifest=$expectedHash, disk=$diskHash")
                        }
                    }
                    foreach ($dp in $diskFiles.Keys) {
                        if ($dp -eq 'package-manifest.json') { continue }
                        if (-not $manifestMap.ContainsKey($dp)) {
                            $failures.Add("Unexpected extra file in extracted directory: $dp")
                        }
                    }
                }
            }
        }
    }
    elseif ($failures.Count -eq 0) {
        $failures.Add("Manifest JSON could not be validated ($manifestSourceLabel).")
    }

    return [pscustomobject]@{
        Valid          = ($failures.Count -eq 0)
        Failures       = $failures.ToArray()
        ZipPath        = $zipPath
        ArchiveSha256  = $actualZipSha
        ManifestPath   = $manifestSourceLabel
        Manifest       = $manifest
        ProvenanceMode = if ($NoGit) { 'StandaloneExternalAnchor' } else { 'RepositoryBacked' }
    }
}

if ($Mode -eq 'PreparePackage') {
    $branch = (Invoke-GitUtf8Text -RepositoryRoot $repoRoot -Arguments @('branch', '--show-current')).Trim()
    $targetRef = if ([string]::IsNullOrWhiteSpace($SourceCommit)) { 'HEAD' } else { Assert-SafeGitRevisionRef -RefValue $SourceCommit -ParameterName 'SourceCommit' }
    $resolvedCommit = (Invoke-GitUtf8Text -RepositoryRoot $repoRoot -Arguments @('rev-parse', '--verify', "${targetRef}^{commit}")).Trim()
    $shortCommit = $resolvedCommit.Substring(0, 7)

    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
        $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
        $OutputDirectory = Join-Path $repoRoot "TestResults\m040a1-source-package-$shortCommit-$stamp"
    }
    elseif (-not [System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory = Join-Path $repoRoot $OutputDirectory
    }

    $fullOut = [System.IO.Path]::GetFullPath($OutputDirectory)
    $historicalProtectedPath = [System.IO.Path]::GetFullPath((Join-Path $repoRoot "TestResults\$historicalOverlayDirName"))
    if ($fullOut.Equals($historicalProtectedPath, [System.StringComparison]::OrdinalIgnoreCase) -or
        $fullOut.StartsWith($historicalProtectedPath.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to write into protected historical overlay directory: $historicalProtectedPath"
    }
    if ((Test-Path -LiteralPath $fullOut) -and (@(Get-ChildItem -LiteralPath $fullOut -Force).Count -gt 0)) {
        throw "OutputDirectory already exists and is non-empty (must use a fresh directory): $fullOut"
    }

    # Resolve full transitive dependency closure strictly from committed Git revision
    $closure = Resolve-CommittedClosure -RepositoryRoot $repoRoot -CommitSha $resolvedCommit -EntryProject $entryProjectPath

    # Fail closed if any file in the committed build/test closure has uncommitted local edits or untracked files
    $wtStatus = Get-WorkingTreeStatusEntries -RepositoryRoot $repoRoot
    $dirtyClosurePaths = New-Object System.Collections.Generic.List[string]
    foreach ($st in $wtStatus) {
        $isInClosure = ($rootBuildFiles -contains $st.Path) -or ($committedSupportDocs -contains $st.Path)
        if (-not $isInClosure) {
            foreach ($pDir in $closure.ProjectDirs) {
                if ($st.Path.StartsWith($pDir, [System.StringComparison]::OrdinalIgnoreCase)) {
                    $isInClosure = $true
                    break
                }
            }
        }
        if ($isInClosure) {
            $dirtyClosurePaths.Add("$($st.Code) $($st.Path)")
        }
    }
    if ($dirtyClosurePaths.Count -gt 0) {
        throw "Uncommitted changes detected inside the M040A.1 build/test closure (refusing ambiguous source package): $($dirtyClosurePaths -join '; ')"
    }

    $fileBytesMap = @{}
    $manifestFilesList = New-Object System.Collections.Generic.List[object]
    $includedPaths = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)

    foreach ($rel in $closure.Paths) {
        $pathErr = Test-SafePackageRelativePath -RelativePath $rel
        if ($pathErr) {
            throw "Committed closure file failed safety validation: $pathErr"
        }
        $bytes = Invoke-GitRawBytes -RepositoryRoot $repoRoot -Arguments @('show', "${resolvedCommit}:${rel}")
        $secretHits = Test-BufferForSensitiveData -RelativePath $rel -Bytes $bytes
        if ($secretHits.Count -gt 0) {
            throw "Sensitive data scan blocked packaging of committed file: $($secretHits -join '; ')"
        }
        $sha = Get-Sha256HexFromBytes -Bytes $bytes
        $fileBytesMap[$rel] = $bytes
        [void]$includedPaths.Add($rel)
        $manifestFilesList.Add([ordered]@{
            path         = $rel
            bytes        = $bytes.Length
            sha256       = $sha
            sourceOrigin = 'committed'
            gitBlobOid   = $closure.TrackedBlobs[$rel]
        })
    }

    # Optional explicitly included working-tree operational docs/scripts (never src/, tests/, or root build configs)
    $explicitWtCount = 0
    foreach ($rawWt in @($IncludeWorkingTreeFiles)) {
        if ([string]::IsNullOrWhiteSpace($rawWt)) { continue }
        $rel = ($rawWt -replace '\\', '/').Trim()
        $pathErr = Test-SafePackageRelativePath -RelativePath $rel
        if ($pathErr) {
            throw "Explicit working-tree file failed safety validation: $pathErr"
        }
        if (-not (Test-AllowedWorkingTreeRelativePath -RelativePath $rel)) {
            throw "Only reviewed docs/*.md or scripts/*.ps1 may be explicitly bundled from the working tree (rejected: $rel)."
        }
        if ($includedPaths.Contains($rel)) {
            throw "Working-tree override cannot replace a committed closure file: $rel"
        }

        $abs = Join-Path $repoRoot ($rel -replace '/', '\')
        if (-not (Test-Path -LiteralPath $abs)) {
            throw "Explicit working-tree file not found: $rel"
        }
        $fi = Get-Item -LiteralPath $abs -Force
        if (($fi.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Refusing to package reparse point / symlink: $rel"
        }
        $bytes = [System.IO.File]::ReadAllBytes($abs)
        $secretHits = Test-BufferForSensitiveData -RelativePath $rel -Bytes $bytes
        if ($secretHits.Count -gt 0) {
            throw "Sensitive data scan blocked packaging of working-tree file: $($secretHits -join '; ')"
        }
        $sha = Get-Sha256HexFromBytes -Bytes $bytes
        $headSha = $null
        if ($closure.TrackedBlobs.ContainsKey($rel)) {
            $headBytes = Invoke-GitRawBytes -RepositoryRoot $repoRoot -Arguments @('show', "${resolvedCommit}:${rel}")
            $headSha = Get-Sha256HexFromBytes -Bytes $headBytes
        }

        $fileBytesMap[$rel] = $bytes
        [void]$includedPaths.Add($rel)
        $explicitWtCount++
        $manifestFilesList.Add([ordered]@{
            path                = $rel
            bytes               = $bytes.Length
            sha256              = $sha
            sourceOrigin        = 'working-tree-explicit'
            committedHeadSha256 = $headSha
            matchesSourceCommit = ($null -ne $headSha -and $headSha -eq $sha)
        })
    }

    # Verify security invariants on the exact bytes being packaged
    $invErrors = Test-SecurityContentInvariants -FileBytesByPath $fileBytesMap
    if ($invErrors.Count -gt 0) {
        throw "Security invariant verification failed before packaging: $($invErrors -join '; ')"
    }

    $sortedEntries = @($manifestFilesList | Sort-Object { $_.path })
    $anchors = @()
    foreach ($anchorPath in $protectedHardeningAnchorPaths) {
        $match = @($sortedEntries | Where-Object { $_.path -eq $anchorPath })
        if ($match.Count -ne 1) {
            throw "Protected hardening anchor missing from sorted package entries: $anchorPath"
        }
        $anchors += [ordered]@{
            path       = $match[0].path
            bytes      = $match[0].bytes
            sha256     = $match[0].sha256
            gitBlobOid = $match[0].gitBlobOid
        }
    }

    $manifest = [ordered]@{
        schemaType                  = 'WinForge.VmAcceptanceSourcePackage'
        schemaVersion               = 2
        packageType                 = 'CleanSourceBaseline'
        generatedUtc                = (Get-Date).ToUniversalTime().ToString('o')
        branch                      = $branch
        sourceCommit                = $resolvedCommit
        entryProject                = $entryProjectPath
        projectClosure              = $closure.Projects
        rootBuildFiles              = $rootBuildFiles
        deploymentExecution         = 'Disabled'
        expectedAcceptanceCaseCount = $expectedAcceptanceTests.Count
        expectedDiagnosticCaseCount = $expectedDiagnosticTests.Count
        expectedAcceptanceCases     = $expectedAcceptanceTests
        expectedDiagnosticCases     = $expectedDiagnosticTests
        protectedHardeningAnchors   = $anchors
        provenanceSummary           = [ordered]@{
            committedFileCount               = $closure.Paths.Count
            explicitWorkingTreeFileCount     = $explicitWtCount
            totalFileCount                   = $sortedEntries.Count
            excludedRepoWorkingTreePathCount = [Math]::Max(0, $wtStatus.Count - $explicitWtCount)
        }
        files                       = $sortedEntries
    }

    New-Item -ItemType Directory -Force -Path $fullOut | Out-Null
    $manifestPath = Join-Path $fullOut 'package-manifest.json'
    $manifestJson = ($manifest | ConvertTo-Json -Depth 10) + "`n"
    Write-Utf8NoBomFile -Path $manifestPath -Content $manifestJson
    $manifestBytes = [System.IO.File]::ReadAllBytes($manifestPath)
    $manifestSha = Get-Sha256HexFromBytes -Bytes $manifestBytes

    $zipPath = Join-Path $fullOut 'm040a1-vm-source-package.zip'
    $zipStream = [System.IO.File]::Open($zipPath, [System.IO.FileMode]::CreateNew, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
    try {
        $zipArchive = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false)
        try {
            $mEntry = $zipArchive.CreateEntry('package-manifest.json', [System.IO.Compression.CompressionLevel]::Optimal)
            $es = $mEntry.Open()
            try { $es.Write($manifestBytes, 0, $manifestBytes.Length) } finally { $es.Dispose() }

            foreach ($itemEntry in $sortedEntries) {
                $relPath = $itemEntry.path
                $payload = $fileBytesMap[$relPath]
                $zEntry = $zipArchive.CreateEntry($relPath, [System.IO.Compression.CompressionLevel]::Optimal)
                $zs = $zEntry.Open()
                try { $zs.Write($payload, 0, $payload.Length) } finally { $zs.Dispose() }
            }
        }
        finally {
            $zipArchive.Dispose()
        }
    }
    finally {
        $zipStream.Dispose()
    }

    $zipSha = Get-Sha256HexFromFile -FilePath $zipPath
    $shaSummary = @(
        "$zipSha  m040a1-vm-source-package.zip"
        "$manifestSha  package-manifest.json"
    ) -join "`n"
    Write-Utf8NoBomFile -Path (Join-Path $fullOut 'package-sha256.txt') -Content ($shaSummary + "`n")

    # Immediately self-verify the generated package against $resolvedCommit and $zipSha
    $verifyResult = Invoke-VerifyPackageCore -TargetPath $fullOut -ExpectedSha $resolvedCommit -ExpectedZipSha256 $zipSha
    if (-not $verifyResult.Valid) {
        foreach ($f in $verifyResult.Failures) { Write-Host "  [SELF-VERIFY FAIL] $f" -ForegroundColor Red }
        throw "Self-verification of newly created package failed ($($verifyResult.Failures.Count) issue(s))."
    }

    Write-Host "[OK] Created and verified clean source package: $fullOut" -ForegroundColor Green
    Write-Host "  Source Commit       : $resolvedCommit ($branch)"
    Write-Host "  Project Closure     : $($closure.Projects.Count) projects ($($closure.Projects -join ', '))"
    Write-Host "  Files               : $($sortedEntries.Count) total ($($closure.Paths.Count) committed, $explicitWtCount working-tree-explicit)"
    Write-Host "  Manifest SHA-256    : $manifestSha"
    Write-Host "  Archive SHA-256     : $zipSha"
    Write-Host "  Deployment Execution: Disabled"
    Write-Host 'Next operator step: follow docs/MILESTONE_040A1_VM_ACCEPTANCE_MANUAL.md Addendum 3 inside the disposable Hyper-V VM.' -ForegroundColor Cyan
    exit 0
}

if ($Mode -eq 'VerifyPackage') {
    if ([string]::IsNullOrWhiteSpace($PackagePath)) {
        throw 'Mode=VerifyPackage requires -PackagePath <path-to-package-dir-or-zip-or-manifest>.'
    }

    $result = Invoke-VerifyPackageCore -TargetPath $PackagePath -ExtractedDir $ExtractedDirectory -ExpectedSha $ExpectedCommit -ExpectedZipSha256 $ExpectedArchiveSha256 -NoGit:$SkipGitCheck
    if (-not $result.Valid) {
        Write-Host "=== VM Transfer Package Verification: REJECTED ($($result.Failures.Count) issue(s)) ===" -ForegroundColor Red
        foreach ($err in $result.Failures) {
            Write-Host "  [REJECT] $err" -ForegroundColor Red
        }
        exit 1
    }

    $m = $result.Manifest
    $prov = Get-JsonPropertyValue -Object $m -PropertyName 'provenanceSummary'
    $zipSha = if ($result.ArchiveSha256) { $result.ArchiveSha256 } else { '(none)' }
    $provLabel = if ($result.ProvenanceMode -eq 'StandaloneExternalAnchor') {
        'Standalone External Anchor (verified against operator-supplied ExpectedCommit + ExpectedArchiveSha256; no local .git check)'
    }
    else {
        'Repository-Backed (verified against local Git commit + full committed closure)'
    }
    Write-Host '=== VM Transfer Package Verification: PASSED ===' -ForegroundColor Green
    Write-Host "  Provenance Mode     : $provLabel"
    Write-Host "  Schema              : $(Get-JsonPropertyValue -Object $m -PropertyName 'schemaType') v$(Get-JsonPropertyValue -Object $m -PropertyName 'schemaVersion') ($(Get-JsonPropertyValue -Object $m -PropertyName 'packageType'))"
    Write-Host "  Source Commit       : $(Get-JsonPropertyValue -Object $m -PropertyName 'sourceCommit')"
    Write-Host "  Files Verified      : $(Get-JsonPropertyValue -Object $prov -PropertyName 'totalFileCount') ($(Get-JsonPropertyValue -Object $prov -PropertyName 'committedFileCount') committed, $(Get-JsonPropertyValue -Object $prov -PropertyName 'explicitWorkingTreeFileCount') working-tree-explicit)"
    Write-Host "  Archive SHA-256     : $zipSha"
    Write-Host "  Acceptance/Diag     : $(Get-JsonPropertyValue -Object $m -PropertyName 'expectedAcceptanceCaseCount') StagingSecurity + $(Get-JsonPropertyValue -Object $m -PropertyName 'expectedDiagnosticCaseCount') StagingSecurityDiagnostic"
    Write-Host "  Deployment Execution: $(Get-JsonPropertyValue -Object $m -PropertyName 'deploymentExecution')"
    if (-not [string]::IsNullOrWhiteSpace($ExtractedDirectory)) {
        Write-Host "  Extracted Tree      : VERIFIED ($ExtractedDirectory)"
    }
    exit 0
}

if ($Mode -eq 'AnalyzeTrx') {
    if ([string]::IsNullOrWhiteSpace($TrxDirectory)) {
        throw 'Mode=AnalyzeTrx requires -TrxDirectory <path-to-exported-vm-trx-folder>.'
    }
    $resolvedDir = if ([System.IO.Path]::IsPathRooted($TrxDirectory)) { $TrxDirectory } else { Join-Path $repoRoot $TrxDirectory }
    if (-not (Test-Path -LiteralPath $resolvedDir)) {
        throw "TRX directory not found: $resolvedDir"
    }

    $trxFiles = @(Get-ChildItem -LiteralPath $resolvedDir -Filter '*.trx' -File | Sort-Object Name)
    if ($trxFiles.Count -eq 0) {
        throw "No .trx files found in $resolvedDir."
    }

    $outcomes = New-Object System.Collections.Generic.List[object]
    $jsonEvidenceCount = 0
    $blockedRows = 0
    $daclAbLines = 0
    $linkedDiagLines = 0
    $readOnlyContextLines = 0

    $maxTrxBytes = 64MB
    $xmlSettings = New-Object System.Xml.XmlReaderSettings
    $xmlSettings.DtdProcessing = [System.Xml.DtdProcessing]::Prohibit
    $xmlSettings.XmlResolver = $null
    $xmlSettings.MaxCharactersInDocument = 67108864

    foreach ($file in $trxFiles) {
        if ($file.Length -gt $maxTrxBytes) {
            throw "TRX file exceeds 64 MB safety limit: $($file.FullName)"
        }
        $doc = New-Object System.Xml.XmlDocument
        $doc.XmlResolver = $null
        $stream = [System.IO.File]::OpenRead($file.FullName)
        try {
            $reader = [System.Xml.XmlReader]::Create($stream, $xmlSettings)
            try {
                $doc.Load($reader)
            }
            finally {
                $reader.Dispose()
            }
        }
        finally {
            $stream.Dispose()
        }
        foreach ($res in $doc.SelectNodes("//*[local-name()='UnitTestResult']")) {
            $outcomes.Add([pscustomobject]@{
                Trx      = $file.Name
                TestName = $res.GetAttribute('testName')
                Outcome  = $res.GetAttribute('outcome')
                Duration = $res.GetAttribute('duration')
            })
        }
        foreach ($stdout in $doc.SelectNodes("//*[local-name()='StdOut']")) {
            foreach ($line in ($stdout.InnerText -split '\r?\n')) {
                $trimmed = $line.Trim()
                if ($trimmed.StartsWith('{') -and $trimmed.EndsWith('}')) {
                    $jsonEvidenceCount++
                    if ($trimmed -match 'SecurityBoundaryBlocked') { $blockedRows++ }
                    if ($trimmed -match '"WinForge\.DaclMaskAbExperiment\.v1"') { $daclAbLines++ }
                    if ($trimmed -match '"WinForge\.LinkedTokenDiagnostic\.v1"') { $linkedDiagLines++ }
                    if ($trimmed -match '"WinForge\.ReadOnlyRunnerContext\.v1"') { $readOnlyContextLines++ }
                }
            }
        }
    }

    # Partition outcomes strictly into Acceptance (10), Diagnostic (2), and PreparationOnly / Other
    $acceptanceRows = New-Object System.Collections.Generic.List[object]
    $diagnosticRows = New-Object System.Collections.Generic.List[object]
    $otherRows = New-Object System.Collections.Generic.List[object]

    foreach ($row in $outcomes) {
        $isAcc = $false
        foreach ($exp in $expectedAcceptanceTests) {
            if ($row.TestName -eq $exp -or $row.TestName -like "*.$exp") {
                $isAcc = $true
                break
            }
        }
        if ($isAcc) {
            $acceptanceRows.Add($row)
            continue
        }
        $isDiag = $false
        foreach ($diag in $expectedDiagnosticTests) {
            if ($row.TestName -eq $diag -or $row.TestName -like "*.$diag") {
                $isDiag = $true
                break
            }
        }
        if ($isDiag) {
            $diagnosticRows.Add($row)
            continue
        }
        $otherRows.Add($row)
    }

    Write-Host '=== 1. Acceptance Cases (Category=StagingSecurity — 10 Required) ===' -ForegroundColor Cyan
    if ($acceptanceRows.Count -gt 0) {
        $acceptanceRows | Format-Table -AutoSize
    }
    else {
        Write-Host '  (none observed in TRX directory)' -ForegroundColor Yellow
    }

    Write-Host '=== 2. Diagnostic Cases (Category=StagingSecurityDiagnostic — 2 Separate Diagnostics) ===' -ForegroundColor Cyan
    if ($diagnosticRows.Count -gt 0) {
        $diagnosticRows | Format-Table -AutoSize
    }
    else {
        Write-Host '  (none observed in TRX directory)' -ForegroundColor DarkGray
    }

    if ($otherRows.Count -gt 0) {
        Write-Host '=== 3. Preparation-Only / Non-Acceptance Cases (Never Credited as Acceptance) ===' -ForegroundColor DarkCyan
        $otherRows | Format-Table -AutoSize
    }

    $missingAcc = @()
    $notPassedAcc = @()
    $passedAccCount = 0
    $skippedAccCount = 0
    $failedAccCount = 0
    foreach ($expected in $expectedAcceptanceTests) {
        $matches = @($acceptanceRows | Where-Object { $_.TestName -eq $expected -or $_.TestName -like "*.$expected" })
        if ($matches.Count -eq 0) {
            $missingAcc += $expected
        }
        elseif (@($matches | Where-Object { $_.Outcome -ne 'Passed' }).Count -gt 0) {
            $nonPassOutcomes = @($matches | Where-Object { $_.Outcome -ne 'Passed' } | ForEach-Object { $_.Outcome } | Sort-Object -Unique)
            if (@($nonPassOutcomes | Where-Object { $_ -eq 'Failed' }).Count -gt 0) { $failedAccCount++ }
            else { $skippedAccCount++ }
            $notPassedAcc += "$expected ($($nonPassOutcomes -join ','))"
        }
        else {
            $passedAccCount++
        }
    }

    $diagPassed = 0
    $diagSkipped = 0
    $diagFailed = 0
    $diagMissing = @()
    foreach ($diagName in $expectedDiagnosticTests) {
        $dMatches = @($diagnosticRows | Where-Object { $_.TestName -eq $diagName -or $_.TestName -like "*.$diagName" })
        if ($dMatches.Count -eq 0) {
            $diagMissing += $diagName
        }
        elseif (@($dMatches | Where-Object { $_.Outcome -ne 'Passed' }).Count -gt 0) {
            $dNonPass = @($dMatches | Where-Object { $_.Outcome -ne 'Passed' } | ForEach-Object { $_.Outcome } | Sort-Object -Unique)
            if (@($dNonPass | Where-Object { $_ -eq 'Failed' }).Count -gt 0) { $diagFailed++ }
            else { $diagSkipped++ }
        }
        else {
            $diagPassed++
        }
    }

    Write-Host '=== TRX Classification Summary ===' -ForegroundColor Cyan
    Write-Host "  Acceptance (StagingSecurity, 10 expected)          : Passed=$passedAccCount | Failed=$failedAccCount | NotExecuted/Skipped=$skippedAccCount | Missing=$($missingAcc.Count)"
    Write-Host "  Diagnostic (StagingSecurityDiagnostic, 2 separate) : Passed=$diagPassed | Failed=$diagFailed | NotExecuted/Skipped=$diagSkipped | NotPresent=$($diagMissing.Count)"
    Write-Host "  Preparation-Only / Other Cases                     : $($otherRows.Count) (ReadOnlyRunnerContext JSON lines: $readOnlyContextLines)"
    Write-Host "  JSON Evidence Lines                                : Total=$jsonEvidenceCount | SecurityBoundaryBlocked=$blockedRows | DaclAb=$daclAbLines | LinkedTokenDiag=$linkedDiagLines"

    if ($diagFailed -gt 0 -or $diagSkipped -gt 0) {
        Write-Host '[NOTE] Diagnostic cases are reported separately from acceptance; review non-passed diagnostics before closing root-cause items.' -ForegroundColor Yellow
    }

    if ($missingAcc.Count -gt 0 -or $notPassedAcc.Count -gt 0 -or $blockedRows -gt 0) {
        if ($missingAcc.Count -gt 0) { Write-Host "Missing acceptance cases: $($missingAcc -join ', ')" -ForegroundColor Red }
        if ($notPassedAcc.Count -gt 0) { Write-Host "Non-passed acceptance cases (Skip is NotExecuted): $($notPassedAcc -join '; ')" -ForegroundColor Red }
        if ($blockedRows -gt 0) { Write-Host 'SecurityBoundaryBlocked detected in stdout evidence.' -ForegroundColor Red }
        Write-Host 'Classification: INCOMPLETE / NOT ACCEPTED (retain SecurityBoundaryPartial; deployment remains Disabled).' -ForegroundColor Yellow
        exit 1
    }

    Write-Host 'All 10 expected Category=StagingSecurity acceptance cases reported Passed with 0 skips and 0 SecurityBoundaryBlocked rows.' -ForegroundColor Green
    Write-Host 'NOTE: Automated TRX parsing supports operator review; human evidence sign-off & separate M040B launch review remain mandatory. Deployment remains Disabled.' -ForegroundColor Cyan
    exit 0
}
