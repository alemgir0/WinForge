<#
.SYNOPSIS
    Offline tests for scripts/vm-setup/Move-WinForgeWorkspace.ps1 (dev-VM workspace export/import).

.DESCRIPTION
    Uses a synthetic Git repository under %TEMP% (no real repo, no network). Covers:
      WT-01 default export = working tree only: no .git, no evidence/output folders; pinned-hash import works.
      WT-02 export fails closed on credential/secret file patterns (.env, auth.json, *.pfx, *.PEM, *token*).
      WT-03 -IncludeGitHistory round-trip: Git state matches, no reflog (.git/logs), no identity by default.
      WT-04 -ExpectedArchiveSha256 is mandatory for import; a wrong value is rejected.
      WT-05 tampered archives (re-hashed, correct pinned hash) are rejected and nothing is created:
            extra entry, missing entry, '.GIT/hooks' case variant, backslash traversal, ADS name, trailing-dot
            '.git.' alias, case-duplicate entries, .git entry in a history-less archive.
    PowerShell 7 only (the mover requires it). Exit code 0 = all PASS, 1 = any FAIL.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Host 'BLOCKED: PowerShell 7 required.' -ForegroundColor Yellow; exit 2 }

$repoRoot = Split-Path -Parent $PSScriptRoot
$mover = Join-Path $repoRoot 'scripts\vm-setup\Move-WinForgeWorkspace.ps1'
$results = [Collections.Generic.List[object]]::new()
$work = Join-Path ([IO.Path]::GetTempPath()) ('WinForge_WorkspaceTransfer_' + [guid]::NewGuid().ToString('N'))
Add-Type -AssemblyName System.IO.Compression

function Invoke-Case([string]$Id, [string]$Name, [scriptblock]$Body) {
    try { & $Body; $results.Add([pscustomobject]@{ Id = $Id; Status = 'PASS' }); Write-Host ("[PASS] {0,-6} {1}" -f $Id, $Name) }
    catch {
        $results.Add([pscustomobject]@{ Id = $Id; Status = 'FAIL' })
        Write-Host ("[FAIL] {0,-6} {1}" -f $Id, $Name) -ForegroundColor Red
        Write-Host ("       ERROR: {0}" -f $_.Exception.Message) -ForegroundColor Red
    }
}
function Assert-True($Condition, [string]$Message) { if (-not $Condition) { throw "ASSERT_TRUE FAILED: $Message" } }
function Invoke-Git([string]$Root, [string[]]$GitArgs) {
    $out = & git -C $Root -c user.name=Synthetic -c user.email=synthetic@example.invalid -c core.autocrlf=false @GitArgs 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git $($GitArgs -join ' ') failed: $out" }
    return $out
}
function Get-ZipNames([string]$Zip) {
    $z = [IO.Compression.ZipFile]::OpenRead($Zip)
    try { return @($z.Entries | ForEach-Object FullName) } finally { $z.Dispose() }
}
function Get-Sha([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash }

function New-SourceRepo([string]$Root, [hashtable]$Extra = @{}) {
    New-Item -ItemType Directory -Path $Root -Force | Out-Null
    $null = Invoke-Git $Root @('init', '-q', '-b', 'main')
    $files = @{ 'WinForge.slnx' = '<Solution />'; 'src/App/Program.cs' = 'class P { }'; 'README.md' = 'x' }
    foreach ($k in $files.Keys) { $p = Join-Path $Root $k; New-Item -ItemType Directory -Path (Split-Path $p) -Force | Out-Null; [IO.File]::WriteAllText($p, $files[$k]) }
    $null = Invoke-Git $Root @('add', '-A'); $null = Invoke-Git $Root @('commit', '-q', '-m', 'init')
    $null = Invoke-Git $Root @('config', 'user.name', 'Synthetic Person'); $null = Invoke-Git $Root @('config', 'user.email', 'synthetic@example.invalid')
    # untracked, not ignored: evidence + build output (must not be exported by default)
    foreach ($k in @('TestResults/run1/report.txt', 'src/App/bin/Debug/app.dll')) {
        $p = Join-Path $Root $k; New-Item -ItemType Directory -Path (Split-Path $p) -Force | Out-Null; [IO.File]::WriteAllText($p, 'out')
    }
    foreach ($k in $Extra.Keys) { $p = Join-Path $Root $k; New-Item -ItemType Directory -Path (Split-Path $p) -Force | Out-Null; [IO.File]::WriteAllText($p, $Extra[$k]) }
}

function Read-ZipEntries([string]$Zip) {
    $map = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal)   # case-sensitive keys
    $z = [IO.Compression.ZipFile]::OpenRead($Zip)
    try {
        foreach ($e in $z.Entries) {
            $ms = [IO.MemoryStream]::new(); $s = $e.Open(); $s.CopyTo($ms); $s.Dispose()
            $map[$e.FullName] = $ms.ToArray()
        }
    }
    finally { $z.Dispose() }
    return $map
}
function Write-ZipEntries([string]$Zip, $Map) {
    if (Test-Path -LiteralPath $Zip) { Remove-Item -LiteralPath $Zip -Force }
    $fs = [IO.File]::Open($Zip, 'CreateNew')
    $z = [IO.Compression.ZipArchive]::new($fs, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($k in $Map.Keys) { $e = $z.CreateEntry($k); $s = $e.Open(); $s.Write($Map[$k], 0, $Map[$k].Length); $s.Dispose() }
    }
    finally { $z.Dispose(); $fs.Dispose() }
}
function Get-Manifest($Map) { [Text.Encoding]::UTF8.GetString($Map['transfer.json']) | ConvertFrom-Json -AsHashtable }
function Set-Manifest($Map, $Manifest) { $Map['transfer.json'] = [Text.Encoding]::UTF8.GetBytes(($Manifest | ConvertTo-Json -Depth 8)) }
function Get-BytesSha([byte[]]$Bytes) { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes)) }

function Assert-ImportRejected([string]$Zip, [string]$Pattern, [string]$Label) {
    $dest = Join-Path $work ('dst_' + [guid]::NewGuid().ToString('N'))
    $msg = $null
    try { $null = & $mover -Import -ArchivePath $Zip -Repository $dest -ExpectedArchiveSha256 (Get-Sha $Zip) 3>$null } catch { $msg = $_.Exception.Message }
    Assert-True ($null -ne $msg) "$Label rejected"
    Assert-True ($msg -match $Pattern) "$Label message matches '$Pattern' (got: $msg)"
    Assert-True (-not (Test-Path -LiteralPath $dest)) "$Label created nothing"
    Assert-True (@(Get-ChildItem -LiteralPath $work -Directory -Filter '.winforge-import-*' -Force).Count -eq 0) "$Label left no staging folder"
}

try {
    New-Item -ItemType Directory -Path $work -Force | Out-Null
    $src = Join-Path $work 'src\repo'
    New-SourceRepo $src
    $xfer = Join-Path $work 'xfer'

    $script:defaultZip = $null
    Invoke-Case 'WT-01' 'Default export is working tree only; pinned-hash import reproduces the files' {
        $r = & $mover -Export -Repository $src -TransferDirectory $xfer
        $script:defaultZip = $r.Archive
        $names = Get-ZipNames $r.Archive
        Assert-True (-not $r.GitIncluded) 'GitIncluded false'
        Assert-True (@($names | Where-Object { $_ -like 'repo/.git/*' }).Count -eq 0) 'no .git entries'
        Assert-True (@($names | Where-Object { $_ -like 'repo/TestResults/*' -or $_ -like '*/bin/*' }).Count -eq 0) 'no evidence/output entries'
        Assert-True ($names -contains 'repo/src/App/Program.cs') 'source file exported'
        Assert-True ($r.SkippedOutputFiles -eq 2) "output files skipped (got $($r.SkippedOutputFiles))"
        $dst = Join-Path $work 'dst_default'
        $i = & $mover -Import -ArchivePath $r.Archive -Repository $dst -ExpectedArchiveSha256 $r.SHA256 3>$null
        Assert-True ($i.GitIncluded -eq $false) 'import reports no git'
        Assert-True ((Get-Content -LiteralPath (Join-Path $dst 'src\App\Program.cs') -Raw) -eq 'class P { }') 'content identical'
        Assert-True (-not (Test-Path -LiteralPath (Join-Path $dst '.git'))) 'no .git created'
    }

    Invoke-Case 'WT-02' 'Export fails closed on credential/secret file patterns and writes no archive' {
        foreach ($bad in @('.env', 'config/auth.json', 'certs/site.pfx', 'keys/SERVER.PEM', 'docs/api_token.txt')) {
            $s = Join-Path $work ('secret_' + [guid]::NewGuid().ToString('N'))
            New-SourceRepo $s @{ $bad = 'synthetic' }
            $out = Join-Path $work ('xfer_' + [guid]::NewGuid().ToString('N'))
            $msg = $null
            try { $null = & $mover -Export -Repository $s -TransferDirectory $out } catch { $msg = $_.Exception.Message }
            Assert-True ($null -ne $msg -and $msg -match [regex]::Escape($bad)) "blocked and named: $bad (got: $msg)"
            Assert-True (-not (Test-Path -LiteralPath $out) -or @(Get-ChildItem -LiteralPath $out -Filter *.zip).Count -eq 0) "no archive for $bad"
        }
    }

    Invoke-Case 'WT-03' '-IncludeGitHistory round-trip keeps Git state, never exports reflogs or identity by default' {
        $r = & $mover -Export -Repository $src -TransferDirectory $xfer -IncludeGitHistory
        $names = Get-ZipNames $r.Archive
        Assert-True ($r.GitIncluded) 'GitIncluded true'
        Assert-True (@($names | Where-Object { $_ -like 'repo/.git/objects/*' }).Count -gt 0) 'objects exported'
        Assert-True (@($names | Where-Object { $_ -like 'repo/.git/logs/*' }).Count -eq 0) 'no reflog entries'
        $z = [IO.Compression.ZipFile]::OpenRead($r.Archive)
        try { $sr = [IO.StreamReader]::new(($z.Entries | Where-Object FullName -eq 'repo/.git/config').Open()); $cfg = $sr.ReadToEnd(); $sr.Dispose() } finally { $z.Dispose() }
        Assert-True ($cfg -notmatch 'synthetic@example') 'identity not exported by default'
        $dst = Join-Path $work 'dst_git'
        $i = & $mover -Import -ArchivePath $r.Archive -Repository $dst -ExpectedArchiveSha256 $r.SHA256 3>$null
        Assert-True ($i.GitStateMatches -eq $true) 'Git state matches'
    }

    Invoke-Case 'WT-04' '-ExpectedArchiveSha256 is mandatory for import; a wrong value is rejected' {
        $meta = (Get-Command $mover).Parameters['ExpectedArchiveSha256'].ParameterSets['Import']
        Assert-True ($meta.IsMandatory) 'mandatory in the Import parameter set'
        $dest = Join-Path $work 'dst_wronghash'
        $msg = $null
        try { $null = & $mover -Import -ArchivePath $script:defaultZip -Repository $dest -ExpectedArchiveSha256 ('0' * 64) } catch { $msg = $_.Exception.Message }
        Assert-True ($msg -match 'ExpectedArchiveSha256') "wrong hash rejected (got: $msg)"
        Assert-True (-not (Test-Path -LiteralPath $dest)) 'nothing created'
    }

    Invoke-Case 'WT-05' 'Tampered archives are rejected (Windows path rules, exact manifest match) and create nothing' {
        $base = Read-ZipEntries $script:defaultZip
        $n = 0
        $variant = {
            param([scriptblock]$Mutate, [string]$Pattern, [string]$Label)
            $m = [Collections.Specialized.OrderedDictionary]::new([StringComparer]::Ordinal); foreach ($k in $base.Keys) { $m[$k] = $base[$k] }
            & $Mutate $m
            $zip = Join-Path $work ("tampered_{0}.zip" -f ($script:n++))
            Write-ZipEntries $zip $m
            Assert-ImportRejected -Zip $zip -Pattern $Pattern -Label $Label
        }
        $script:n = 0
        & $variant { param($m) $m['repo/extra.txt'] = [byte[]](1, 2) } 'manifest dışında' 'extra entry'
        & $variant { param($m) $m.Remove('repo/README.md') } 'arşivde yok' 'missing entry'
        & $variant { param($m)
            $bytes = [Text.Encoding]::UTF8.GetBytes('#!/bin/sh')
            $m['repo/.GIT/hooks/post-checkout'] = $bytes
            $man = Get-Manifest $m; $man.Files += @{ Path = '.GIT/hooks/post-checkout'; SHA256 = (Get-BytesSha $bytes) }; Set-Manifest $m $man } 'Git denetim' '.GIT/hooks case variant'
        & $variant { param($m) $m['repo\..\..\evil.txt'] = [byte[]](1) } 'Geçersiz aktarım yolu' 'backslash traversal'
        & $variant { param($m) $m['repo/README.md:evil'] = [byte[]](1) } 'Geçersiz aktarım yolu' 'ADS entry'
        & $variant { param($m)
            $bytes = [Text.Encoding]::UTF8.GetBytes('[core]')
            $m['repo/.git./config'] = $bytes
            $man = Get-Manifest $m; $man.Files += @{ Path = '.git./config'; SHA256 = (Get-BytesSha $bytes) }; Set-Manifest $m $man } 'Geçersiz aktarım yolu' "trailing-dot '.git.' alias"
        & $variant { param($m) $m['repo/readme.MD'] = $m['repo/README.md'] } 'aynı adlı' 'case-duplicate entry'
        & $variant { param($m)
            $bytes = [Text.Encoding]::UTF8.GetBytes('ref: refs/heads/main')
            $m['repo/.git/HEAD'] = $bytes
            $man = Get-Manifest $m; $man.Files += @{ Path = '.git/HEAD'; SHA256 = (Get-BytesSha $bytes) }; Set-Manifest $m $man } 'Git geçmişi içermeyen' '.git entry in a history-less archive'
    }
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

$failed = @($results | Where-Object Status -ne 'PASS').Count
Write-Host ''
Write-Host ("TOTAL: {0} | Passed={1} | Failed={2}" -f $results.Count, ($results.Count - $failed), $failed)
if ($failed -gt 0 -or $results.Count -eq 0) { exit 1 }
exit 0
