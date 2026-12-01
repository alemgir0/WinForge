#requires -Version 7.0
# Development tooling only. NEVER called by the test runner or application.
# Run manually only in an independently provisioned disposable Windows VM.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$FixtureRoot,
    [switch]$DisposableVmConfirmed
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not $DisposableVmConfirmed -or
    $env:WINFORGE_RUN_STAGING_SECURITY_TESTS -ne '1' -or $env:WINFORGE_DISPOSABLE_TEST_VM -ne '1') {
    throw 'Manual disposable-VM confirmation and both explicit environment assertions are required. These assertions do not prove VM identity.'
}
$fixtureIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
try {
    $fixturePrincipal = [Security.Principal.WindowsPrincipal]::new($fixtureIdentity)
    if (-not $fixturePrincipal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'An already elevated VM console is required. This script never elevates.'
    }
} finally { $fixtureIdentity.Dispose() }
if ($FixtureRoot -cnotmatch '^[A-Za-z]:\\WinForgeSecurityLab$') {
    throw 'Only a dedicated <drive>:\WinForgeSecurityLab root is supported.'
}
$fixtureFull = [IO.Path]::GetFullPath($FixtureRoot)
$fixtureVolumePath = [IO.Path]::GetPathRoot($fixtureFull)
$fixtureDrive = [IO.DriveInfo]::new($fixtureVolumePath)
if ($fixtureDrive.DriveType -ne [IO.DriveType]::Fixed -or $fixtureDrive.DriveFormat -ne 'NTFS') {
    throw 'An existing local fixed NTFS volume inside the disposable VM is required. No volume is provisioned or formatted.'
}
if (([IO.File]::GetAttributes($fixtureVolumePath) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw 'A reparse-point volume root is not supported.'
}
$fixtureParentAcl = Get-Acl -LiteralPath $fixtureVolumePath
$fixtureRaw = [Security.AccessControl.RawSecurityDescriptor]::new($fixtureParentAcl.GetSecurityDescriptorBinaryForm(), 0)
$fixtureTrusted = @('S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
if ($null -eq $fixtureRaw.Owner -or $fixtureRaw.Owner.Value -notin $fixtureTrusted -or $null -eq $fixtureRaw.DiscretionaryAcl) {
    throw 'The volume-root owner and DACL must be reviewed; no automatic repair is permitted.'
}
foreach ($fixtureAce in $fixtureRaw.DiscretionaryAcl) {
    if (($fixtureAce.AceFlags -band [Security.AccessControl.AceFlags]::InheritOnly) -ne 0) { continue }
    if ($fixtureAce -isnot [Security.AccessControl.CommonAce] -or $fixtureAce.IsCallback) { throw 'Unsupported parent ACE.' }
    if ($fixtureAce.AceQualifier -eq [Security.AccessControl.AceQualifier]::AccessAllowed -and
        $fixtureAce.SecurityIdentifier.Value -notin $fixtureTrusted -and
        ($fixtureAce.AccessMask -band 0x500D0150) -ne 0) { throw 'Unprivileged parent mutation/replacement rights; refusing fixture creation.' }
}
if ($fixtureRaw.Owner.Value -eq 'S-1-5-32-544') {
    $fixtureOwnerReadRestricted = @($fixtureRaw.DiscretionaryAcl | Where-Object {
        $_ -is [Security.AccessControl.CommonAce] -and -not $_.IsCallback -and
        $_.SecurityIdentifier.Value -eq 'S-1-3-4' -and
        $_.AceQualifier -eq [Security.AccessControl.AceQualifier]::AccessAllowed -and
        ($_.AceFlags -band [Security.AccessControl.AceFlags]::InheritOnly) -eq 0 -and
        ($_.AccessMask -band 0x20000) -ne 0
    }).Count -gt 0
    if (-not $fixtureOwnerReadRestricted) { throw 'Administrators-owned ancestor lacks the required non-mutating OWNER RIGHTS restriction. No repair is performed.' }
}
if (Test-Path -LiteralPath $fixtureFull) { throw 'Fixture already exists. It will never be reused, repaired or deleted by this bootstrap script.' }

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class WinForgeStagingFixtureBootstrap {
    [StructLayout(LayoutKind.Sequential)] public struct SA { public uint Length; public IntPtr Descriptor; public int Inherit; }
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)] public static extern bool CreateDirectoryW(string path, ref SA attributes);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    public static extern SafeFileHandle CreateFileW(string path, uint access, uint share, ref SA attributes, uint disposition, uint flags, IntPtr template);
}
'@
$fixtureSd = [Security.AccessControl.RawSecurityDescriptor]::new('O:BAG:BAD:P(A;OICI;RC;;;OW)(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)')
$fixtureBytes = [byte[]]::new($fixtureSd.BinaryLength)
$fixtureSd.GetBinaryForm($fixtureBytes, 0)
$fixturePin = [Runtime.InteropServices.GCHandle]::Alloc($fixtureBytes, [Runtime.InteropServices.GCHandleType]::Pinned)
try {
    $fixtureSa = [WinForgeStagingFixtureBootstrap+SA]::new()
    $fixtureSa.Length = [Runtime.InteropServices.Marshal]::SizeOf($fixtureSa)
    $fixtureSa.Descriptor = $fixturePin.AddrOfPinnedObject()
    foreach ($fixturePath in @($fixtureFull, [IO.Path]::Combine($fixtureFull, 'scratch'))) {
        if (-not [WinForgeStagingFixtureBootstrap]::CreateDirectoryW($fixturePath, [ref]$fixtureSa)) {
            throw [ComponentModel.Win32Exception]::new([Runtime.InteropServices.Marshal]::GetLastWin32Error())
        }
    }
    $fixtureMarker = [IO.Path]::Combine($fixtureFull, 'disposable-security-fixture.json')
    $fixtureHandle = [WinForgeStagingFixtureBootstrap]::CreateFileW($fixtureMarker, 0x40000000, 0, [ref]$fixtureSa, 1, 0x00200000, [IntPtr]::Zero)
    if ($fixtureHandle.IsInvalid) {
        $fixtureError = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
        $fixtureHandle.Dispose()
        throw [ComponentModel.Win32Exception]::new($fixtureError)
    }
    $fixtureStream = [IO.FileStream]::new($fixtureHandle, [IO.FileAccess]::Write)
    try {
        $fixtureJson = @{ schemaType='WinForge.DisposableSecurityFixture'; schemaVersion=1; disposableVm=$true; fixtureId=[guid]::NewGuid().ToString() } | ConvertTo-Json -Compress
        $fixtureMarkerBytes = [Text.Encoding]::UTF8.GetBytes($fixtureJson)
        $fixtureStream.Write($fixtureMarkerBytes, 0, $fixtureMarkerBytes.Length)
        $fixtureStream.Flush($true)
    } finally { $fixtureStream.Dispose() }
    Write-Output 'Disposable fixture created with restrictive descriptors at creation. Runtime tests will independently validate it. This is not VM attestation or execution authorization.'
} finally { $fixturePin.Free() }
# On failure, partial protected resources remain for VM-operator inspection. No recursive cleanup.
