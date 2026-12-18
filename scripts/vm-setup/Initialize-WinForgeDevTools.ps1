#Requires -Version 5.1
[CmdletBinding()]
param(
    [string] $ArchivePath,
    [ValidatePattern('^[0-9a-fA-F]{64}$')]
    [string] $ExpectedArchiveSha256,
    [string] $Repository = (Join-Path $env:USERPROFILE 'source\WinForge-dev'),
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string] $CodexVersion = '0.174.0',
    [switch] $SkipWinApp,
    [switch] $RunFullSafe,
    [string] $ExpectedComputerName
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ($env:OS -ne 'Windows_NT' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'Bu paket Windows 11 x64 ve 64 bit PowerShell için hazırlandı.'
}
if ($ExpectedComputerName -and $env:COMPUTERNAME -ine $ExpectedComputerName) {
    throw "Kurulum hedefi $ExpectedComputerName, açık oturum $env:COMPUTERNAME. VMConnect ile hedef VM içinde PowerShell aç."
}

$repo = [IO.Path]::GetFullPath($Repository)
$solution = Join-Path $repo 'WinForge.slnx'
if ($ArchivePath) {
    if (-not $ExpectedArchiveSha256) {
        throw '-ArchivePath ile -ExpectedArchiveSha256 zorunlu: dışa aktarım çıktısındaki SHA256 değerini bağımsız bir kanaldan ver.'
    }
    $ArchivePath = (Get-Item -LiteralPath $ArchivePath).FullName
    if (-not (Test-Path -LiteralPath "$ArchivePath.sha256" -PathType Leaf)) {
        throw "Arşivin SHA-256 dosyası eksik: $ArchivePath.sha256"
    }
    if (Test-Path -LiteralPath $repo) {
        throw "Hedef mevcut: $repo. Aktarım daha önce tamamlandıysa -ArchivePath olmadan yeniden başlat."
    }
}
elseif (-not (Test-Path -LiteralPath $solution -PathType Leaf)) {
    throw 'WinForge checkout henüz yok. İlk kurulumda -ArchivePath belirt.'
}

function Get-ApplicationPath([string] $Name) {
    $command = Get-Command $Name -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -ne $command) { $command.Source }
}

function Refresh-ToolPath {
    $locations = @(
        $env:Path
        [Environment]::GetEnvironmentVariable('Path', 'Machine')
        [Environment]::GetEnvironmentVariable('Path', 'User')
        (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps')
        (Join-Path $env:ProgramFiles 'Git\cmd')
        (Join-Path $env:ProgramFiles 'nodejs')
        (Join-Path $env:APPDATA 'npm')
    )
    $env:Path = (($locations -split ';' | Where-Object { $_ } | Select-Object -Unique) -join ';')
}

Refresh-ToolPath
$winget = Get-ApplicationPath 'winget.exe'
if (-not $winget) {
    throw 'WinGet bulunamadı. App Installer güncellendikten sonra bu komutu yeniden çalıştır.'
}

function Install-WinGetTool([string] $Id) {
    Write-Host "WinGet kurulumu: $Id"
    & $winget install --id $Id --exact --source winget --silent --no-upgrade --accept-package-agreements --accept-source-agreements
    if ($LASTEXITCODE -ne 0) {
        throw "WinGet $Id için çıkış kodu $LASTEXITCODE döndürdü."
    }
    Refresh-ToolPath
}

$pwsh = if ($PSVersionTable.PSEdition -eq 'Core') {
    Join-Path $PSHOME 'pwsh.exe'
} else {
    Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe'
}
if (-not (Get-ApplicationPath 'git.exe')) { Install-WinGetTool 'Git.Git' }
if (-not (Test-Path -LiteralPath $pwsh -PathType Leaf)) { Install-WinGetTool 'Microsoft.PowerShell' }
if (-not (Get-ApplicationPath 'npm.cmd')) { Install-WinGetTool 'OpenJS.NodeJS.LTS' }
$python = Get-ApplicationPath 'py.exe'
if ($python) {
    & $python -3.13 --version
    if ($LASTEXITCODE -ne 0) { $python = $null }
}
if (-not $python) { Install-WinGetTool 'Python.Python.3.13' }

$git = Get-ApplicationPath 'git.exe'
$node = Get-ApplicationPath 'node.exe'
$npm = Get-ApplicationPath 'npm.cmd'
$python = Get-ApplicationPath 'py.exe'
if (-not ($git -and $node -and $npm -and $python -and (Test-Path -LiteralPath $pwsh -PathType Leaf))) {
    throw 'Kurulan araçlardan biri henüz bulunamadı. Yeni terminal açıp aynı komutu yeniden çalıştır.'
}

if ($ArchivePath) {
    $mover = Join-Path $PSScriptRoot 'Move-WinForgeWorkspace.ps1'
    $moverArgs = @('-NoProfile', '-NonInteractive', '-File', $mover, '-Import', '-ArchivePath', $ArchivePath, '-Repository', $repo,
        '-ExpectedArchiveSha256', $ExpectedArchiveSha256)
    & $pwsh @moverArgs
    if ($LASTEXITCODE -ne 0) { throw "Workspace aktarımı başarısız: $LASTEXITCODE" }
}

$globalJson = Join-Path $repo 'global.json'
$sdkVersion = '10.0.303'
if (Test-Path -LiteralPath $globalJson -PathType Leaf) {
    $pin = Get-Content -LiteralPath $globalJson -Raw | ConvertFrom-Json
    $sdkVersion = [string]$pin.sdk.version
}
if ($sdkVersion -notmatch '^(?<channel>\d+\.\d+)\.\d+$') {
    throw "Beklenen kararlı .NET SDK sürümü bulunamadı: $sdkVersion"
}
$channel = $Matches.channel
$dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$sdkInstalled = $false
if (Test-Path -LiteralPath $dotnet -PathType Leaf) {
    $sdkInstalled = [bool](& $dotnet --list-sdks | Where-Object { $_ -match ('^' + [regex]::Escape($sdkVersion) + ' ') })
}

if (-not $sdkInstalled) {
    Write-Host ".NET SDK kurulumu: $sdkVersion"
    $metadataUri = "https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/$channel/releases.json"
    $metadata = Invoke-RestMethod -Uri $metadataUri -TimeoutSec 60
    $sdkFile = $metadata.releases |
        ForEach-Object { $_.PSObject.Properties['sdks'].Value } |
        Where-Object version -EQ $sdkVersion |
        ForEach-Object { $_.files } |
        Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'dotnet-sdk-win-x64.exe' } |
        Select-Object -First 1

    if ($null -eq $sdkFile) { throw "Microsoft yayın kaydında SDK bulunamadı: $sdkVersion" }
    $sdkUri = [uri]$sdkFile.url
    $trustedHosts = @('builds.dotnet.microsoft.com', 'download.visualstudio.microsoft.com', 'dotnetcli.blob.core.windows.net')
    if ($sdkUri.Scheme -ne 'https' -or $sdkUri.Host -notin $trustedHosts -or $sdkFile.hash -notmatch '^[a-fA-F0-9]{128}$') {
        throw 'Microsoft SDK yayın kaydında beklenmeyen URL veya SHA-512 değeri.'
    }
    $sdkTemp = Join-Path ([IO.Path]::GetTempPath()) ('winforge-sdk-' + [guid]::NewGuid().ToString('N') + '.exe')
    try {
        Invoke-WebRequest -UseBasicParsing -Uri $sdkUri -OutFile $sdkTemp -TimeoutSec 900
        if ((Get-FileHash -LiteralPath $sdkTemp -Algorithm SHA512).Hash -ine $sdkFile.hash) {
            throw 'SDK yükleyicisinin SHA-512 değeri Microsoft yayını ile eşleşmiyor.'
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $sdkTemp
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '\bMicrosoft Corporation\b') {
            throw 'SDK yükleyicisinin Microsoft Authenticode imzası doğrulanamadı.'
        }
        $installer = Start-Process -FilePath $sdkTemp -Verb RunAs -ArgumentList '/install', '/quiet', '/norestart' -Wait -PassThru
        if ($installer.ExitCode -eq 3010) {
            throw 'SDK yükleyicisi yeniden başlatma istiyor. Yeniden başlattıktan sonra -ArchivePath olmadan devam et.'
        }
        if ($installer.ExitCode -ne 0) { throw "SDK yükleyicisi çıkış kodu: $($installer.ExitCode)" }
    }
    finally {
        Remove-Item -LiteralPath $sdkTemp -Force -ErrorAction SilentlyContinue
    }
}
Refresh-ToolPath
if (-not (Test-Path -LiteralPath $dotnet -PathType Leaf)) { throw '.NET SDK kurulumundan sonra dotnet bulunamadı.' }

$npmPrefix = [string](& $npm prefix --global | Select-Object -Last 1)
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($npmPrefix)) { throw 'npm global kurulum yolu bulunamadı.' }
$npmPrefix = $npmPrefix.Trim()
$codex = Join-Path $npmPrefix 'codex.cmd'
$versionPattern = '(^|\s)' + [regex]::Escape($CodexVersion) + '$'
$installedCodex = ''
if (Test-Path -LiteralPath $codex -PathType Leaf) {
    $installedCodex = (& $codex --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0) { $installedCodex = '' }
}
if ($installedCodex -notmatch $versionPattern) {
    Write-Host "Codex CLI kurulumu: $CodexVersion ($npmPrefix)"
    & $npm install --global --prefix $npmPrefix --bin-links=true --include=optional "@openai/codex@$CodexVersion"
    if ($LASTEXITCODE -ne 0) { throw "Codex kurulumu başarısız: $LASTEXITCODE" }
    if (-not (Test-Path -LiteralPath $codex -PathType Leaf)) { throw "npm kurulumu sonrasında codex.cmd bulunamadı: $codex" }
    $installedCodex = (& $codex --version | Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $installedCodex -notmatch $versionPattern) {
        throw "Kurulan Codex CLI sürümü doğrulanamadı. Beklenen: $CodexVersion. Çıktı: $installedCodex"
    }
}
$env:Path = $npmPrefix + ';' + $env:Path

$agySettings = Join-Path $env:USERPROFILE '.gemini\antigravity-cli\settings.json'
if (-not (Test-Path -LiteralPath $agySettings)) {
    $settingsJson = [ordered]@{
        agentMode = 'accept-edits'
        toolPermission = 'proceed-in-sandbox'
        enableTerminalSandbox = $true
        allowNonWorkspaceAccess = $false
    } | ConvertTo-Json
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($agySettings)) | Out-Null
    [IO.File]::WriteAllText($agySettings, $settingsJson, [Text.UTF8Encoding]::new($false))
}

$agy = Join-Path $env:LOCALAPPDATA 'agy\bin\agy.exe'
if (-not (Test-Path -LiteralPath $agy -PathType Leaf)) {
    $previousAgy = Join-Path $env:USERPROFILE '.gemini\bin\agy.exe'
    if (Test-Path -LiteralPath $previousAgy -PathType Leaf) { $agy = $previousAgy }
}
if (-not (Test-Path -LiteralPath $agy -PathType Leaf)) {
    Write-Host 'Antigravity CLI kurulumu'
    $agyTemp = Join-Path ([IO.Path]::GetTempPath()) ('winforge-agy-' + [guid]::NewGuid().ToString('N') + '.ps1')
    $agyInstallerHash = '51C2CB4FADA22CE0228DA71B9506370383D6544BFEBCEC85FE7616A52B805344'
    try {
        Invoke-WebRequest -UseBasicParsing -Uri 'https://antigravity.google/cli/install.ps1' -OutFile $agyTemp -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $agyTemp -Algorithm SHA256).Hash -ine $agyInstallerHash) {
            throw 'Google yükleyicisi güncellenmiş. Resmî Antigravity kurulumuyla agy yükle, sonra -ArchivePath olmadan devam et.'
        }
        Unblock-File -LiteralPath $agyTemp
        & $pwsh -NoProfile -File $agyTemp
        if ($LASTEXITCODE -ne 0) { throw "Antigravity CLI kurulumu başarısız: $LASTEXITCODE" }
    }
    finally {
        Remove-Item -LiteralPath $agyTemp -Force -ErrorAction SilentlyContinue
    }
}
if (-not (Test-Path -LiteralPath $agy -PathType Leaf)) { throw "Antigravity komutu bulunamadı: $agy" }

if (-not $SkipWinApp -and -not (Get-ApplicationPath 'winapp.exe')) {
    try { Install-WinGetTool 'Microsoft.winappcli' }
    catch { Write-Warning "WinApp CLI kurulumu daha sonra tamamlanabilir. $($_.Exception.Message)" }
}

Push-Location -LiteralPath $repo
try {
    $actualSdk = (& $dotnet --version | Select-Object -Last 1)
    if ($LASTEXITCODE -ne 0 -or -not $actualSdk) { throw 'Repo içinde dotnet SDK çözümlenemedi.' }
    Write-Host "Repo .NET SDK: $actualSdk (istenen $sdkVersion)"
    & $git --version
    & $pwsh --version
    & $node --version
    & $python -3.13 --version
    if ($LASTEXITCODE -ne 0) { throw 'Python 3.13 başlatılamadı.' }
    Write-Host $installedCodex
    & $agy --version
    if ($LASTEXITCODE -ne 0) { throw 'Antigravity CLI başlatılamadı.' }
    $winapp = Get-ApplicationPath 'winapp.exe'
    if ($winapp) { & $winapp --version }
    if (-not $SkipWinApp -and -not $winapp) { Write-Warning 'WinApp CLI yeni oturumda ayrıca doğrulanmalı.' }

    & $git --no-optional-locks log -1 --format='%h %s'
    & $git --no-optional-locks status --short --branch
    if ($LASTEXITCODE -ne 0) { throw 'Git çalışma ağacı doğrulanamadı.' }
    foreach ($path in '.agents/skills/winforge-harness-iteration/SKILL.md', '.codex/config.toml') {
        if (Test-Path -LiteralPath $path -PathType Leaf) { Write-Host "Workspace yapılandırması: $path" }
    }

    if ($RunFullSafe) {
        & $pwsh -NoProfile -File (Join-Path $repo 'scripts\validate.ps1') -Level FullSafe
        if ($LASTEXITCODE -ne 0) { throw "FullSafe doğrulaması başarısız: $LASTEXITCODE" }
    }
}
finally { Pop-Location }
