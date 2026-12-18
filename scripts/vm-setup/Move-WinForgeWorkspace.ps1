#Requires -Version 7.0
[CmdletBinding(DefaultParameterSetName = 'Export')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Export')]
    [switch] $Export,
    [Parameter(Mandatory, ParameterSetName = 'Import')]
    [switch] $Import,
    [string] $Repository,
    [Parameter(ParameterSetName = 'Export')]
    [string] $TransferDirectory = 'C:\WinForge-Transfer',
    # Opt-in: raw Git repository data (objects, refs, index; never reflogs). Default = working tree files only.
    [Parameter(ParameterSetName = 'Export')]
    [switch] $IncludeGitHistory,
    # Opt-in: evidence/output folders under TestResults/ (see -EvidenceDirectories). Default = none.
    [Parameter(ParameterSetName = 'Export')]
    [switch] $IncludeEvidence,
    [Parameter(ParameterSetName = 'Export')]
    [string[]] $EvidenceDirectories = @(
        'TestResults/batch3-review-20261204-r2',
        'TestResults/safe-20261204-164054',
        'TestResults/safe-20261204-163803',
        'TestResults/m040a1-operator-package'
    ),
    [Parameter(ParameterSetName = 'Export')]
    [switch] $IncludeGitIdentity,
    [Parameter(Mandatory, ParameterSetName = 'Import')]
    [string] $ArchivePath,
    # Required: the archive SHA-256 obtained over an independent channel from the export output.
    [Parameter(Mandatory, ParameterSetName = 'Import')]
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $ExpectedArchiveSha256
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $Repository) {
    $Repository = if ($Export) { 'C:\Full\Half\WinForge-dev' } else { Join-Path $env:USERPROFILE 'source\WinForge-dev' }
}
$gitExecutable = (Get-Command git -CommandType Application | Select-Object -First 1).Source
$utf8 = [Text.UTF8Encoding]::new($false, $true)
$comparison = [StringComparison]::OrdinalIgnoreCase
$format = 'WinForge-workspace-transfer-2'
$maxManifestBytes = 64MB

foreach ($variable in 'GIT_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE', 'GIT_COMMON_DIR', 'GIT_NAMESPACE',
    'GIT_OBJECT_DIRECTORY', 'GIT_ALTERNATE_OBJECT_DIRECTORIES') {
    if ([Environment]::GetEnvironmentVariable($variable)) {
        throw "Bu aktarımı Git yönlendirmesi olmayan bir PowerShell oturumunda çalıştır. Etkin değişken: $variable"
    }
}

function Invoke-LocalGit {
    param([string] $Root, [string[]] $Arguments, [int[]] $Allowed = @(0))
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $gitExecutable
    $start.WorkingDirectory = $Root
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $utf8
    $start.StandardErrorEncoding = $utf8
    # core.fsmonitor=false: never start a configured filesystem-monitor command (it would run on `git status`).
    foreach ($value in (@('--no-optional-locks', '-c', 'core.fsmonitor=false') + $Arguments)) {
        $start.ArgumentList.Add($value)
    }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        $process.WaitForExit()
        $output = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -notin $Allowed) { throw "Git $($Arguments[0]) çıkış $($process.ExitCode). `n$errorText" }
        return $output
    }
    finally { $process.Dispose() }
}

function ConvertTo-TransferPath([string] $Raw) {
    # Windows rules: '\' and '/' are both separators (normalized to '/'); rejects rooted/drive paths, ':' (ADS),
    # '.'/'..' and empty segments, control and wildcard characters, segments ending in '.' or ' ' (Windows trims
    # them, e.g. '.git.' -> '.git'), 8.3 aliases ('GIT~1') and reserved device names.
    if ([string]::IsNullOrEmpty($Raw)) { throw 'Geçersiz aktarım yolu: (boş)' }
    $path = $Raw.Replace('\', '/')
    if ($path.StartsWith('/') -or $path.EndsWith('/') -or $path -match '[\x00-\x1f:*?"<>|]' -or $path.Contains('//')) {
        throw "Geçersiz aktarım yolu: $Raw"
    }
    foreach ($segment in $path.Split('/')) {
        if ($segment -eq '.' -or $segment -eq '..' -or $segment.EndsWith('.') -or $segment.EndsWith(' ') -or
            $segment -match '~\d' -or $segment -imatch '^(?:CON|PRN|AUX|NUL|COM\d|LPT\d|CONIN\$|CONOUT\$)(?:\..*)?$') {
            throw "Geçersiz aktarım yolu: $Raw"
        }
    }
    return $path
}

function Get-RelativeSafePath([string] $Root, [string] $Relative) {
    $normalized = ConvertTo-TransferPath $Relative
    $full = [IO.Path]::GetFullPath((Join-Path $Root $normalized))
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    if (-not $full.StartsWith($prefix, $comparison)) { throw "Kök dışında aktarım yolu: $Relative" }
    return $full
}

function Assert-NoReparsePoint([string] $Root, [string] $Path) {
    $current = $Path
    while (-not $current.Equals($Root, $comparison)) {
        $item = Get-Item -LiteralPath $current -Force -ErrorAction SilentlyContinue
        if ($null -ne $item -and ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Aktarım yolu junction veya symlink içeriyor: $current"
        }
        $current = [IO.Path]::GetDirectoryName($current)
        if ([string]::IsNullOrEmpty($current)) { throw "Repo dışında aktarım yolu: $Path" }
    }
}

function Get-GitState([string] $Root) {
    [ordered]@{
        Head   = (Invoke-LocalGit $Root @('rev-parse', '--verify', 'HEAD')).Trim()
        Branch = (Invoke-LocalGit $Root @('branch', '--show-current')).Trim()
        Refs   = Invoke-LocalGit $Root @('for-each-ref', '--format=%(objectname) %(refname)')
        Status = Invoke-LocalGit $Root @('status', '--porcelain=v1', '-z', '--untracked-files=all', '--no-renames', '--ignore-submodules=none')
    }
}

function Assert-SameGitState($Expected, $Actual) {
    foreach ($key in 'Head', 'Branch', 'Refs', 'Status') {
        if ([string]$Expected[$key] -cne [string]$Actual[$key]) {
            throw "Git durumu eşleşmedi: $key. Kaynak ve hedefi incele."
        }
    }
}

function Select-ExportedGitStatus([string] $Status, $DroppedPaths) {
    # Untracked ('??') records of paths that are deliberately not exported (build/test output) are removed, so the
    # imported tree can be compared with the source. Records: 'XY path' separated by NUL (-z, --no-renames).
    if ($DroppedPaths.Count -eq 0) { return $Status }
    $kept = foreach ($record in $Status.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)) {
        if ($record.StartsWith('?? ') -and $DroppedPaths.Contains($record.Substring(3))) { continue }
        $record
    }
    if (@($kept).Count -eq 0) { return '' }
    return ((@($kept) -join [char]0) + [char]0)
}

function Remove-TransferTempItem([string] $Path) {
    try {
        if (Test-Path -LiteralPath $Path) {
            Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
        }
    }
    catch {
        Write-Warning "Geçici aktarım yolu temizlenemedi: $Path. $($_.Exception.Message)" -WarningAction Continue
    }
}

function Copy-TransferFile([string] $SourceRoot, [string] $TargetRoot, [string] $Relative) {
    $sourcePath = Get-RelativeSafePath $SourceRoot $Relative
    Assert-NoReparsePoint $SourceRoot $sourcePath
    $targetPath = Get-RelativeSafePath $TargetRoot $Relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($targetPath)) | Out-Null
    [IO.File]::Copy($sourcePath, $targetPath, $false)
    [pscustomobject]@{
        Path = $Relative
        SHA256 = (Get-FileHash -LiteralPath $targetPath -Algorithm SHA256).Hash
    }
}

function Get-TreePaths([string] $Root, [string] $RelativeDirectory) {
    $path = Get-RelativeSafePath $Root $RelativeDirectory
    Assert-NoReparsePoint $Root $path
    if (-not (Test-Path -LiteralPath $path -PathType Container)) { return }
    foreach ($item in (Get-ChildItem -LiteralPath $path -Force)) {
        $relative = [IO.Path]::GetRelativePath($Root, $item.FullName).Replace('\', '/')
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Aktarım ağacı junction veya symlink içeriyor: $relative"
        }
        if ($item.PSIsContainer) { Get-TreePaths $Root $relative }
        else { $relative }
    }
}

function Test-SensitiveTransferPath([string] $Relative) {
    # Known credential/secret file patterns (file name, case-insensitive). Export fails closed on any match.
    $name = $Relative.Substring($Relative.LastIndexOf('/') + 1)
    return ($name -imatch '^(?:\.env(?:\..*)?|auth\.json|credentials(?:\.json)?|\.git-credentials|\.netrc|\.npmrc|\.pypirc|id_(?:rsa|dsa|ecdsa|ed25519))$' -or
        $name -imatch '\.(?:key|pfx|p12|pem|kdbx|snk|ppk|jks|keystore|publishsettings)$' -or
        $name -imatch '(?:secret|token)')
}

function Test-OutputTransferPath([string] $Relative) {
    # Build/test output and evidence folders are never part of the default package.
    return ($Relative -imatch '^(?:TestResults|artifacts|publish|dist)/' -or $Relative -imatch '(?:^|/)(?:bin|obj)/')
}

function Test-AllowedGitPath([string] $Relative) {
    # Only repository data is accepted from an archive (case-insensitive, like NTFS): no hooks, modules, worktrees,
    # alternates, reflogs, config other than .git/config, or nested .git directories.
    $segments = $Relative.Split('/')
    $gitSegment = [Array]::FindIndex($segments, [Predicate[string]] { param($s) $s.Equals('.git', [StringComparison]::OrdinalIgnoreCase) })
    if ($gitSegment -lt 0) { return $true }
    if ($gitSegment -ne 0) { return $false }
    if ($Relative -iin @('.git/HEAD', '.git/index', '.git/packed-refs', '.git/shallow', '.git/config', '.git/info/exclude', '.git/info/attributes')) { return $true }
    if ($Relative -imatch '^\.git/sharedindex\.[0-9a-f]{40,64}$') { return $true }
    if ($Relative -imatch '^\.git/objects/info/') { return $false }
    return ($Relative -imatch '^\.git/(?:objects|refs|reftable)/')
}

function Write-SanitizedGitConfig([string] $ArchivedConfig, [string] $TargetConfig) {
    # Never trust .git/config from an archive (core.fsmonitor, core.sshCommand, hooksPath, include, filter/diff
    # drivers, aliases ... can execute commands). Rebuild it from a strict allowlist of keys and values, parsed
    # here as text (no git process reads the archived file) before the first git call on the imported tree.
    $allowedScalar = @{
        'core.repositoryformatversion' = '^[01]$'
        'core.filemode'                = '^(?:true|false)$'
        'core.ignorecase'              = '^(?:true|false)$'
        'core.symlinks'                = '^(?:true|false)$'
        'core.logallrefupdates'        = '^(?:true|false)$'
        'core.autocrlf'                = '^(?:true|false|input)$'
        'core.eol'                     = '^(?:lf|crlf|native)$'
        'core.safecrlf'                = '^(?:true|false|warn)$'
        'extensions.objectformat'      = '^(?:sha1|sha256)$'
        'extensions.refstorage'        = '^(?:files|reftable)$'
        'user.name'                    = '^[^\x00-\x1f"\\]{1,128}$'
        'user.email'                   = '^[^\x00-\x1f"\\\s]{1,254}$'
    }
    $values = [ordered]@{}
    $multi = [Collections.Generic.List[string[]]]::new()
    $section = $null
    $subsection = $null
    $dropped = 0
    if (Test-Path -LiteralPath $ArchivedConfig -PathType Leaf) {
        foreach ($raw in [IO.File]::ReadAllLines($ArchivedConfig, $utf8)) {
            $line = $raw.Trim()
            if ($line.Length -eq 0 -or $line.StartsWith('#') -or $line.StartsWith(';')) { continue }
            if ($line -cmatch '^\[(?<s>[A-Za-z0-9.-]+)(?:\s+"(?<sub>[A-Za-z0-9._/-]+)")?\]$') {
                $section = $Matches.s.ToLowerInvariant(); $subsection = if ($Matches.ContainsKey('sub')) { $Matches.sub } else { $null }
                continue
            }
            if ($line -cmatch '^\[') { $section = $null; $subsection = $null; $dropped++; continue }
            if ($null -eq $section -or $line -cnotmatch '^(?<k>[A-Za-z][A-Za-z0-9-]*)\s*=\s*(?<v>[^"\\;#]*?)\s*$') { $dropped++; continue }
            $key = $Matches.k.ToLowerInvariant(); $value = $Matches.v
            if ($null -eq $subsection) {
                $full = "$section.$key"
                if ($full -ceq 'core.bare' -and $value -ceq 'false') { continue }   # always written as false below
                if ($allowedScalar.Contains($full) -and $value -cmatch $allowedScalar[$full]) { $values[$full] = $value } else { $dropped++ }
            }
            elseif ($section -ceq 'branch' -and $key -ceq 'remote' -and $value -cmatch '^[A-Za-z0-9._-]{1,64}$') { $multi.Add(@('branch', $subsection, 'remote', $value)) }
            elseif ($section -ceq 'branch' -and $key -ceq 'merge' -and $value -cmatch '^refs/heads/[A-Za-z0-9._/-]{1,200}$') { $multi.Add(@('branch', $subsection, 'merge', $value)) }
            elseif ($section -ceq 'remote' -and $key -ceq 'fetch' -and $value -cmatch '^\+?refs/[A-Za-z0-9._/*-]{1,200}:refs/[A-Za-z0-9._/*-]{1,200}$') { $multi.Add(@('remote', $subsection, 'fetch', $value)) }
            else { $dropped++ }
        }
    }
    $sb = [Text.StringBuilder]::new()
    [void]$sb.Append("[core]`n")
    $formatVersion = if ($values.Contains('core.repositoryformatversion')) { $values['core.repositoryformatversion'] } else { '0' }
    [void]$sb.Append("`trepositoryformatversion = $formatVersion`n`tbare = false`n`tfsmonitor = false`n")
    foreach ($k in @($values.Keys)) {
        if ($k -ceq 'core.repositoryformatversion') { continue }
        if ($k.StartsWith('core.')) { [void]$sb.Append("`t$($k.Substring(5)) = $($values[$k])`n") }
    }
    foreach ($group in 'extensions', 'user') {
        $keys = @($values.Keys | Where-Object { $_.StartsWith("$group.") })
        if ($keys.Count -eq 0) { continue }
        [void]$sb.Append("[$group]`n")
        foreach ($k in $keys) { [void]$sb.Append("`t$($k.Substring($group.Length + 1)) = $($values[$k])`n") }
    }
    foreach ($entry in $multi) { [void]$sb.Append("[$($entry[0]) `"$($entry[1])`"]`n`t$($entry[2]) = $($entry[3])`n") }
    [IO.File]::WriteAllText($TargetConfig, $sb.ToString(), $utf8)
    return $dropped
}

function Write-PortableGitConfig([string] $SourceRoot, [string] $TargetRoot) {
    $configPath = Join-Path $TargetRoot '.git/config'
    $settings = @(
        'core.repositoryformatversion', 'core.bare', 'core.filemode', 'core.ignorecase', 'core.symlinks',
        'core.logallrefupdates', 'core.autocrlf', 'core.eol', 'core.safecrlf',
        'extensions.objectformat', 'extensions.refstorage'
    )
    # Git identity (PII) is excluded unless explicitly requested.
    if ($IncludeGitIdentity) { $settings += @('user.name', 'user.email') }
    foreach ($key in $settings) {
        $values = Invoke-LocalGit $SourceRoot @('config', '--null', '--get', $key) @(0, 1)
        if ($values) {
            $value = $values.TrimEnd([char]0)
            Invoke-LocalGit $TargetRoot @('config', '--file', $configPath, '--replace-all', $key, $value) | Out-Null
        }
    }
    $localConfig = Invoke-LocalGit $SourceRoot @('config', '--local', '--no-includes', '--null', '--list')
    foreach ($record in $localConfig.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)) {
        $parts = $record.Split("`n", 2)
        if ($parts.Count -eq 2 -and $parts[0] -match '^(branch\..+\.(remote|merge)|remote\..+\.fetch)$') {
            Invoke-LocalGit $TargetRoot @('config', '--file', $configPath, '--add', $parts[0], $parts[1]) | Out-Null
        }
    }
    [pscustomobject]@{
        Path = '.git/config'
        SHA256 = (Get-FileHash -LiteralPath $configPath -Algorithm SHA256).Hash
    }
}

if ($Export) {
    if ($IncludeGitIdentity -and -not $IncludeGitHistory) { throw '-IncludeGitIdentity yalnız -IncludeGitHistory ile anlamlıdır.' }
    $source = (Get-Item -LiteralPath $Repository -Force).FullName
    $top = (Invoke-LocalGit $source @('rev-parse', '--show-toplevel')).Trim()
    if (-not [IO.Path]::GetFullPath($top).Equals($source, $comparison) -or
        -not (Test-Path -LiteralPath (Join-Path $source 'WinForge.slnx') -PathType Leaf)) {
        throw "WinForge repo kökünü belirt: $source"
    }
    Assert-NoReparsePoint $source (Join-Path $source '.git')
    if (-not (Test-Path -LiteralPath (Join-Path $source '.git') -PathType Container)) {
        throw 'Ana checkout bekleniyor. Linked worktree klasörünü kaynak olarak kullanma.'
    }
    foreach ($state in 'index.lock', 'MERGE_HEAD', 'CHERRY_PICK_HEAD', 'REVERT_HEAD', 'rebase-merge', 'rebase-apply', 'sequencer',
        'objects/info/alternates', 'objects/info/http-alternates') {
        if (Test-Path -LiteralPath (Join-Path $source ".git/$state")) {
            throw "Önce açık Git işlemini veya alternatif object store durumunu çöz: .git/$state"
        }
    }
    $activeHooks = @(
        Get-ChildItem -LiteralPath (Join-Path $source '.git/hooks') -File -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -notlike '*.sample' }
    )
    $customHookPath = Invoke-LocalGit $source @('config', '--get', 'core.hooksPath') @(0, 1)
    $hooksNeedReview = $activeHooks.Count -gt 0 -or -not [string]::IsNullOrWhiteSpace($customHookPath)

    $transfer = [IO.Path]::GetFullPath($TransferDirectory)
    $sourcePrefix = $source.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
    if ($transfer.Equals($source, $comparison) -or $transfer.StartsWith($sourcePrefix, $comparison)) {
        throw 'Aktarım klasörünü repo dışında seç.'
    }

    $before = Get-GitState $source
    $indexed = Invoke-LocalGit $source @('ls-files', '--stage', '-z')
    if ($indexed -match '(?:^|\x00)160000 ') { throw 'Submodule bulunan checkout için ayrı aktarım gerekir.' }
    $pathsOutput = Invoke-LocalGit $source @('ls-files', '--cached', '--others', '--exclude-standard', '-z')
    $listed = @($pathsOutput.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries) | Sort-Object -Unique -CaseSensitive)

    # ---- Inventory BEFORE any copy: product files, opt-in evidence, fail-closed secret patterns ------------
    $productPaths = [Collections.Generic.List[string]]::new()
    $droppedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($path in $listed) {
        if (-not (Test-Path -LiteralPath (Get-RelativeSafePath $source $path) -PathType Leaf)) { continue }   # deleted in worktree
        if ($path -imatch '^\.git(?:/|$)') { throw "Git yolu ürün dosyası listesinde: $path" }
        if (Test-OutputTransferPath $path) { [void]$droppedPaths.Add($path); continue }
        $productPaths.Add($path)
    }
    $evidencePaths = [Collections.Generic.List[string]]::new()
    $includedEvidence = [Collections.Generic.List[string]]::new()
    if ($IncludeEvidence) {
        foreach ($directory in $EvidenceDirectories) {
            if ($directory -notmatch '^TestResults/') { throw "Kanıt klasörü TestResults altında olmalı: $directory" }
            if (-not (Test-Path -LiteralPath (Get-RelativeSafePath $source $directory) -PathType Container)) { continue }
            $includedEvidence.Add($directory)
            foreach ($path in (Get-TreePaths $source $directory)) { $evidencePaths.Add($path) }
        }
    }
    foreach ($path in $evidencePaths) { [void]$droppedPaths.Remove($path) }
    $skippedOutput = $droppedPaths.Count
    $sensitive = @(($productPaths + $evidencePaths) | Where-Object { Test-SensitiveTransferPath $_ })
    if ($sensitive.Count -gt 0) {
        throw ("Dışa aktarım durduruldu: kimlik bilgisi/gizli dosya kalıbına uyan yol(lar) var. Repo dışına taşı veya .gitignore ile hariç tut:`n  " +
            ($sensitive -join "`n  "))
    }

    [IO.Directory]::CreateDirectory($transfer) | Out-Null
    $stage = Join-Path ([IO.Path]::GetTempPath()) ('WinForge-transfer-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $stage 'repo'
    $archiveName = 'WinForge-Workspace-{0}-{1}.zip' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), ([guid]::NewGuid().ToString('N').Substring(0, 6))
    $archive = Join-Path $transfer $archiveName
    $partialArchive = "$archive.partial"
    try {
        [IO.Directory]::CreateDirectory($payload) | Out-Null
        $copied = [Collections.Generic.List[object]]::new()
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($path in ($productPaths + $evidencePaths)) {
            if (-not $seen.Add($path)) {
                if ($evidencePaths.Contains($path)) { continue }
                throw "Hedef Windows için aynı adlı dosya yolları var: $path"
            }
            $copied.Add((Copy-TransferFile $source $payload $path))
        }
        if ($IncludeGitHistory) {
            foreach ($path in '.git/HEAD', '.git/index', '.git/packed-refs', '.git/shallow', '.git/info/exclude', '.git/info/attributes') {
                if (Test-Path -LiteralPath (Join-Path $source $path) -PathType Leaf) {
                    $copied.Add((Copy-TransferFile $source $payload $path))
                }
            }
            foreach ($item in (Get-ChildItem -LiteralPath (Join-Path $source '.git') -Filter 'sharedindex.*' -File -Force)) {
                $copied.Add((Copy-TransferFile $source $payload ".git/$($item.Name)"))
            }
            # Reflogs (.git/logs) are never exported: they carry identities and local history beyond the refs.
            foreach ($directory in '.git/objects', '.git/refs', '.git/reftable') {
                foreach ($path in (Get-TreePaths $source $directory)) {
                    $copied.Add((Copy-TransferFile $source $payload $path))
                }
            }
            $copied.Add((Write-PortableGitConfig $source $payload))
        }

        Assert-SameGitState $before (Get-GitState $source)
        foreach ($file in $copied) {
            if ($file.Path -ceq '.git/config') { continue }
            $sourceFile = Get-RelativeSafePath $source $file.Path
            if ((Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash -cne $file.SHA256) {
                throw "Aktarım sırasında dosya değişti: $($file.Path). Açık writer işlemlerini duraklat."
            }
        }

        $manifest = [ordered]@{
            Format = $format
            GitIncluded = [bool]$IncludeGitHistory
            Git = if ($IncludeGitHistory) {
                [ordered]@{ Head = $before.Head; Branch = $before.Branch; Refs = $before.Refs; Status = (Select-ExportedGitStatus $before.Status $droppedPaths) }
            } else { [ordered]@{ Head = $before.Head; Branch = $before.Branch } }
            Files = $copied.ToArray()
            Evidence = $includedEvidence.ToArray()
            SourceGitHooksRequireReview = $hooksNeedReview
        }
        [IO.File]::WriteAllText((Join-Path $stage 'transfer.json'), ($manifest | ConvertTo-Json -Depth 8), $utf8)
        [IO.Compression.ZipFile]::CreateFromDirectory($stage, $partialArchive, [IO.Compression.CompressionLevel]::Optimal, $false)
        $hash = (Get-FileHash -LiteralPath $partialArchive -Algorithm SHA256).Hash
        [IO.File]::Move($partialArchive, $archive)
        $hashPath = "$archive.sha256"
        [IO.File]::WriteAllText($hashPath, "$hash`n", $utf8)
        [pscustomobject]@{
            Archive = $archive
            ChecksumFile = $hashPath
            SHA256 = $hash
            Branch = $before.Branch
            Head = $before.Head
            Files = $copied.Count
            GitIncluded = [bool]$IncludeGitHistory
            Evidence = $includedEvidence.ToArray()
            SkippedOutputFiles = $skippedOutput
            SourceGitHooksRequireReview = $hooksNeedReview
        }
    }
    finally {
        Remove-TransferTempItem $partialArchive
        Remove-TransferTempItem $stage
    }
    return
}

# ================================= Import =================================
$archive = (Get-Item -LiteralPath $ArchivePath).FullName
$destination = [IO.Path]::GetFullPath($Repository)
if (Test-Path -LiteralPath $destination) { throw "Hedef zaten var. Var olan checkout korunuyor: $destination" }
$parent = [IO.Path]::GetDirectoryName($destination)

# Hash verification and extraction use the SAME open FileStream (FileShare.Read: no writer can change the
# archive between hashing and reading it).
$archiveStream = [IO.FileStream]::new($archive, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
$stage = $null
try {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { $actualHash = [Convert]::ToHexString($sha.ComputeHash($archiveStream)) } finally { $sha.Dispose() }
    if ($actualHash -ine $ExpectedArchiveSha256) { throw 'Arşiv SHA-256 değeri bağımsız kanaldan alınan -ExpectedArchiveSha256 ile eşleşmiyor.' }
    $sidecar = "$archive.sha256"
    if (Test-Path -LiteralPath $sidecar -PathType Leaf) {
        $sidecarHash = [IO.File]::ReadAllText($sidecar, $utf8).Trim()
        if ($sidecarHash -ine $actualHash) { throw 'Arşiv ve yanındaki SHA-256 dosyası eşleşmiyor.' }
    }
    $archiveStream.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($archiveStream, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        # ---- 1. Every entry name is validated with Windows rules; no duplicates (case-insensitive) ----------
        $entries = [Collections.Generic.Dictionary[string, IO.Compression.ZipArchiveEntry]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $zip.Entries) {
            $raw = $entry.FullName
            $isDirectory = $raw.EndsWith('/') -or $raw.EndsWith('\')
            $name = ConvertTo-TransferPath ($(if ($isDirectory) { $raw.Substring(0, $raw.Length - 1) } else { $raw }))
            if ($isDirectory) {
                if ($entry.Length -ne 0 -or -not ($name -ceq 'repo' -or $name.StartsWith('repo/', $comparison))) { throw "Arşivde beklenmeyen dizin girdisi: $raw" }
                continue
            }
            if (-not ($name -ceq 'transfer.json' -or $name.StartsWith('repo/', [StringComparison]::Ordinal))) { throw "Arşivde beklenmeyen girdi: $raw" }
            if ($entries.ContainsKey($name)) { throw "Arşivde aynı adlı (büyük/küçük harf duyarsız) girdiler var: $raw" }
            $entries[$name] = $entry
        }
        if (-not $entries.ContainsKey('transfer.json')) { throw 'Arşivde transfer.json yok.' }
        $manifestEntry = $entries['transfer.json']
        if ($manifestEntry.Length -gt $maxManifestBytes) { throw 'transfer.json çok büyük.' }
        $reader = [IO.StreamReader]::new($manifestEntry.Open(), $utf8)
        try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable } finally { $reader.Dispose() }
        if ($manifest.Format -cne $format) { throw 'WinForge transfer manifesti tanınmadı.' }
        $gitIncluded = $manifest.GitIncluded -is [bool] -and $manifest.GitIncluded

        # ---- 2. Manifest paths: same Windows rules + .git allowlist; exact 1:1 match with ZIP entries --------
        $expected = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($file in @($manifest.Files)) {
            $path = ConvertTo-TransferPath ([string]$file.Path)
            if (-not (Test-AllowedGitPath $path)) { throw "Arşivde izin verilmeyen Git denetim dosyası: $path" }
            if (-not $gitIncluded -and $path -imatch '^\.git/') { throw "Git geçmişi içermeyen arşivde .git yolu: $path" }
            if ([string]$file.SHA256 -notmatch '^[0-9a-fA-F]{64}$') { throw "Manifest SHA-256 geçersiz: $path" }
            if ($expected.ContainsKey($path)) { throw "Manifestte aynı adlı yollar var: $path" }
            $expected[$path] = [string]$file.SHA256
        }
        foreach ($name in $entries.Keys) {
            if ($name -ceq 'transfer.json') { continue }
            if (-not $expected.ContainsKey($name.Substring(5))) { throw "Arşivde manifest dışında dosya var: $name" }
        }
        foreach ($path in $expected.Keys) {
            if (-not $entries.ContainsKey("repo/$path")) { throw "Manifestteki dosya arşivde yok: $path" }
        }
        if (-not $expected.ContainsKey('WinForge.slnx')) { throw 'Arşivde WinForge çözümü eksik.' }

        # ---- 3. Extract only manifest files, hashing while writing ------------------------------------------
        [IO.Directory]::CreateDirectory($parent) | Out-Null
        $stage = Join-Path $parent ('.winforge-import-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory($stage) | Out-Null
        $payload = Join-Path $stage 'repo'
        foreach ($path in $expected.Keys) {
            $target = Get-RelativeSafePath $payload $path
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
            $in = $entries["repo/$path"].Open()
            $out = [IO.FileStream]::new($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            $hasher = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
            try {
                $buffer = [byte[]]::new(81920)
                while (($read = $in.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $hasher.AppendData($buffer, 0, $read)
                    $out.Write($buffer, 0, $read)
                }
                $fileHash = [Convert]::ToHexString($hasher.GetHashAndReset())
            }
            finally { $hasher.Dispose(); $out.Dispose(); $in.Dispose() }
            if ($fileHash -ine $expected[$path]) { throw "Arşivdeki dosya manifest ile eşleşmiyor: $path" }
        }
    }
    finally { $zip.Dispose() }
}
catch {
    if ($stage) { Remove-TransferTempItem $stage }
    throw
}
finally { $archiveStream.Dispose() }

try {
    if ($gitIncluded) {
        # A repository with only packed refs still needs the empty refs directory.
        [IO.Directory]::CreateDirectory((Join-Path $payload '.git/refs')) | Out-Null
        # Replace the archived .git/config BEFORE the first git call on the imported tree.
        $configPath = Join-Path $payload '.git/config'
        $archivedConfig = Join-Path $stage 'archived-git-config'
        if (Test-Path -LiteralPath $configPath -PathType Leaf) { [IO.File]::Move($configPath, $archivedConfig) }
        $droppedConfig = Write-SanitizedGitConfig $archivedConfig $configPath
        if ($droppedConfig -gt 0) {
            Write-Warning "Arşivdeki .git/config içinden izin listesi dışındaki $droppedConfig satır atlandı." -WarningAction Continue
        }
        Assert-SameGitState $manifest.Git (Get-GitState $payload)
        Invoke-LocalGit $payload @('fsck', '--connectivity-only', '--no-dangling') | Out-Null
    }
    else {
        Write-Warning ('Arşiv Git geçmişi içermiyor (varsayılan). Hedef bir Git checkout değildir; geçmiş gerekiyorsa ' +
            'git bundle/clone kullan veya dışa aktarımda -IncludeGitHistory ver.') -WarningAction Continue
    }
    [IO.Directory]::Move($payload, $destination)
    if ($manifest.SourceGitHooksRequireReview) {
        Write-Warning 'Kaynakta Git hook yapılandırması bulundu. Yeni VM üzerinde commit öncesinde bu kuralları yeniden kurup doğrula.'
    }
    [pscustomobject]@{
        Repository = $destination
        Branch = $manifest.Git.Branch
        Head = $manifest.Git.Head
        ManifestFiles = $expected.Count
        GitIncluded = $gitIncluded
        GitStateMatches = if ($gitIncluded) { $true } else { $null }
        ArchiveSHA256 = $actualHash
        Evidence = $manifest.Evidence
    }
}
finally {
    Remove-TransferTempItem $stage
}
