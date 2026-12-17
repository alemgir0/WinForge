#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidateSet('Antigravity', 'Codex')]
    [string] $Agent,
    [string] $Repository = (Join-Path $env:USERPROFILE 'source\WinForge-dev'),
    [ValidateSet('Development', 'Review')]
    [string] $Mode = 'Development'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = (Get-Item -LiteralPath $Repository).FullName
if (-not (Test-Path -LiteralPath (Join-Path $repo 'WinForge.slnx') -PathType Leaf)) {
    throw "WinForge repo kökü bekleniyor: $repo"
}
if ($Agent -eq 'Antigravity' -and $Mode -eq 'Review') {
    throw 'Review seçeneği Codex içindir. Antigravity için Development kullan.'
}

Push-Location -LiteralPath $repo
try {
    if ($Agent -eq 'Antigravity') {
        $agyPaths = @(
            (Join-Path $env:LOCALAPPDATA 'agy\bin\agy.exe')
            (Join-Path $env:USERPROFILE '.gemini\bin\agy.exe')
        )
        $agy = $agyPaths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (-not $agy) { $agy = (Get-Command agy.exe -CommandType Application -ErrorAction Stop).Source }
        $previousTelemetry = $env:WINAPP_CLI_TELEMETRY_OPTOUT
        try {
            $env:WINAPP_CLI_TELEMETRY_OPTOUT = '1'
            & $agy --model gemini-pro-orchestrator-neon --mode accept-edits --sandbox
        }
        finally {
            $env:WINAPP_CLI_TELEMETRY_OPTOUT = $previousTelemetry
        }
    }
    else {
        $candidates = @(
            $npmCommand = Get-Command npm.cmd -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
            $npmPath = if ($npmCommand) { $npmCommand.Source } else { Join-Path $env:ProgramFiles 'nodejs\npm.cmd' }
            if (Test-Path -LiteralPath $npmPath -PathType Leaf) {
                $npmPrefix = [string](& $npmPath prefix --global | Select-Object -Last 1)
                if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($npmPrefix)) {
                    Join-Path $npmPrefix.Trim() 'codex.cmd'
                }
            }
            Join-Path $env:APPDATA 'npm\codex.cmd'
            Get-Command codex.cmd, codex.exe -CommandType Application -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty Source
        )
        $codex = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
        if (-not $codex) { throw 'Codex CLI bulunamadı. WinForge araç kurulumunu tamamla.' }

        $sandbox = 'workspace-write'
        $approval = 'on-request'
        if ($Mode -eq 'Review') {
            $sandbox = 'read-only'
            $approval = 'never'
        }
        & $codex --model gpt-6.2-sol --config model_reasoning_effort=max `
            --sandbox $sandbox --ask-for-approval $approval --config sandbox_workspace_write.network_access=false
    }
    if ($LASTEXITCODE -ne 0) { throw "$Agent çıkış kodu: $LASTEXITCODE" }
}
finally {
    Pop-Location
}
