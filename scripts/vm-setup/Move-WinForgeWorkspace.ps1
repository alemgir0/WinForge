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
    [Parameter(ParameterSetName = 'Import')]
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
$comparison = if ($IsWindows) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
$format = 'WinForge-workspace-transfer-1'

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

function Get-RelativeSafePath([string] $Root, [string] $Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or $Relative -match '(^/|\\|:|[\x00-\x1f]|(?:^|/)\.\.?(?:/|$)|//|/$)') {
        throw "Geçersiz aktarım yolu: $Relative"
    }
    Join-Path $Root $Relative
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

function Test-AllowedGitPath([string] $Relative) {
    # Only repository data is accepted from an archive: no hooks, modules, worktrees, alternates or other control files.
    if ($Relative -cnotmatch '^\.git/') { return $true }
    if ($Relative -cin @('.git/HEAD', '.git/index', '.git/packed-refs', '.git/shallow', '.git/config', '.git/info/exclude', '.git/info/attributes')) { return $true }
    if ($Relative -cmatch '^\.git/sharedindex\.[0-9a-f]{40,64}$') { return $true }
    if ($Relative -cmatch '^\.git/objects/info/(?:alternates|http-alternates)$') { return $false }
    return ($Relative -cmatch '^\.git/(?:objects|refs|logs|reftable)/')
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
    [IO.Directory]::CreateDirectory($transfer) | Out-Null

    $before = Get-GitState $source
    $indexed = Invoke-LocalGit $source @('ls-files', '--stage', '-z')
    if ($indexed -match '(?:^|\x00)160000 ') { throw 'Submodule bulunan checkout için ayrı aktarım gerekir.' }
    $pathsOutput = Invoke-LocalGit $source @('ls-files', '--cached', '--others', '--exclude-standard', '-z')
    $paths = @($pathsOutput.Split([char]0, [StringSplitOptions]::RemoveEmptyEntries) | Sort-Object -Unique -CaseSensitive)

    $stage = Join-Path ([IO.Path]::GetTempPath()) ('WinForge-transfer-' + [guid]::NewGuid().ToString('N'))
    $payload = Join-Path $stage 'repo'
    $archiveName = 'WinForge-Workspace-{0}-{1}.zip' -f (Get-Date -Format 'yyyyMMdd-HHmmss'), ([guid]::NewGuid().ToString('N').Substring(0, 6))
    $archive = Join-Path $transfer $archiveName
    $partialArchive = "$archive.partial"
    try {
        [IO.Directory]::CreateDirectory($payload) | Out-Null
        $copied = [Collections.Generic.List[object]]::new()
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($path in $paths) {
            $sourcePath = Get-RelativeSafePath $source $path
            if (-not (Test-Path -LiteralPath $sourcePath -PathType Leaf)) { continue }
            if ($path -match '^\.git(?:/|$)') { throw "Git yolu ürün dosyası listesinde: $path" }
            if (-not $seen.Add($path)) { throw "Hedef Windows için aynı adlı dosya yolları var: $path" }
            $copied.Add((Copy-TransferFile $source $payload $path))
        }
        foreach ($path in '.git/HEAD', '.git/index', '.git/packed-refs', '.git/shallow', '.git/info/exclude', '.git/info/attributes') {
            if (Test-Path -LiteralPath (Join-Path $source $path) -PathType Leaf) {
                $copied.Add((Copy-TransferFile $source $payload $path))
            }
        }
        foreach ($item in (Get-ChildItem -LiteralPath (Join-Path $source '.git') -Filter 'sharedindex.*' -File -Force)) {
            $copied.Add((Copy-TransferFile $source $payload ".git/$($item.Name)"))
        }
        foreach ($directory in '.git/objects', '.git/refs', '.git/logs', '.git/reftable') {
            foreach ($path in (Get-TreePaths $source $directory)) {
                $copied.Add((Copy-TransferFile $source $payload $path))
            }
        }
        $copied.Add((Write-PortableGitConfig $source $payload))

        $includedEvidence = [Collections.Generic.List[string]]::new()
        foreach ($directory in $EvidenceDirectories) {
            if ($directory -notmatch '^TestResults/') { throw "Kanıt klasörü TestResults altında olmalı: $directory" }
            $sourceEvidence = Get-RelativeSafePath $source $directory
            if (-not (Test-Path -LiteralPath $sourceEvidence -PathType Container)) { continue }
            $includedEvidence.Add($directory)
            foreach ($path in (Get-TreePaths $source $directory)) {
                if ($seen.Add($path)) { $copied.Add((Copy-TransferFile $source $payload $path)) }
            }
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
            Git = $before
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
            Evidence = $includedEvidence.ToArray()
            SourceGitHooksRequireReview = $hooksNeedReview
        }
    }
    finally {
        Remove-TransferTempItem $partialArchive
        Remove-TransferTempItem $stage
    }
    return
}

$archive = (Get-Item -LiteralPath $ArchivePath).FullName
$expectedHash = [IO.File]::ReadAllText("$archive.sha256", $utf8).Trim()
$actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
if ($expectedHash -notmatch '^[0-9a-fA-F]{64}$' -or $actualHash -ine $expectedHash) {
    throw 'Arşiv ve SHA-256 dosyası eşleşmiyor.'
}
if ($ExpectedArchiveSha256) {
    if ($actualHash -ine $ExpectedArchiveSha256) { throw 'Arşiv SHA-256 değeri bağımsız kanaldan alınan -ExpectedArchiveSha256 ile eşleşmiyor.' }
}
else {
    $provenanceWarning = ('Yanındaki .sha256 dosyası yalnız bozulmayı yakalar, kaynağı doğrulamaz. Arşivin SHA-256 değerini ({0}) ' +
        'kaynak makinedeki dışa aktarım çıktısıyla bağımsız bir kanaldan karşılaştır ve -ExpectedArchiveSha256 ile ver.') -f $actualHash
    Write-Warning $provenanceWarning -WarningAction Continue
}
$destination = [IO.Path]::GetFullPath($Repository)
if (Test-Path -LiteralPath $destination) { throw "Hedef zaten var. Var olan checkout korunuyor: $destination" }
$parent = [IO.Path]::GetDirectoryName($destination)
[IO.Directory]::CreateDirectory($parent) | Out-Null
$stage = Join-Path $parent ('.winforge-import-' + [guid]::NewGuid().ToString('N'))
try {
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $stage)
    $metadata = Join-Path $stage 'transfer.json'
    $manifest = Get-Content -LiteralPath $metadata -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest.Format -cne $format) { throw 'WinForge transfer manifesti tanınmadı.' }
    $payload = Join-Path $stage 'repo'
    $expectedPaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in $manifest.Files) {
        if (-not (Test-AllowedGitPath ([string]$file.Path))) { throw "Arşivde izin verilmeyen Git denetim dosyası: $($file.Path)" }
        $path = Get-RelativeSafePath $payload $file.Path
        if (-not $expectedPaths.Add($file.Path) -or $file.SHA256 -notmatch '^[0-9a-fA-F]{64}$' -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $file.SHA256) {
            throw "Arşivdeki dosya manifest ile eşleşmiyor: $($file.Path)"
        }
    }
    $actualFiles = @(Get-ChildItem -LiteralPath $payload -File -Recurse -Force)
    if ($actualFiles.Count -ne $expectedPaths.Count -or -not (Test-Path -LiteralPath (Join-Path $payload 'WinForge.slnx') -PathType Leaf)) {
        throw 'Arşivde WinForge çözümü eksik veya manifest dışında dosya var.'
    }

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
    [IO.Directory]::Move($payload, $destination)
    if ($manifest.SourceGitHooksRequireReview) {
        Write-Warning 'Kaynakta Git hook yapılandırması bulundu. Yeni VM üzerinde commit öncesinde bu kuralları yeniden kurup doğrula.'
    }
    [pscustomobject]@{
        Repository = $destination
        Branch = $manifest.Git.Branch
        Head = $manifest.Git.Head
        ManifestFiles = $manifest.Files.Count
        GitStateMatches = $true
        ArchiveSHA256 = $expectedHash
        Evidence = $manifest.Evidence
    }
}
finally {
    Remove-TransferTempItem $stage
}
