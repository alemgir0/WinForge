#Requires -Version 5.1
#Requires -RunAsAdministrator
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)]
    [string] $IsoPath,
    [Parameter(Mandatory)]
    [string] $SwitchName,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9-]{0,14}$')]
    [string] $Name = 'WinForge-Dev01',
    [string] $VmRoot,
    [ValidateRange(2, 32)]
    [int] $Vcpu = 4,
    [ValidateRange(4, 128)]
    [int] $MemoryGB = 8,
    [ValidateRange(64, 2048)]
    [int] $DiskGB = 100,
    [switch] $Start
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module Hyper-V -ErrorAction Stop

$iso = Get-Item -LiteralPath $IsoPath
if ($iso.PSIsContainer -or $iso.Extension -ine '.iso') { throw "Windows 11 ISO dosyası bekleniyor: $IsoPath" }
$networkSwitch = @(Get-VMSwitch | Where-Object Name -EQ $SwitchName)
if ($networkSwitch.Count -ne 1) { throw "Mevcut bir Hyper-V switch adı gir: $SwitchName" }

if (-not $VmRoot) { $VmRoot = (Get-VMHost).VirtualMachinePath }
$root = [IO.Path]::GetFullPath($VmRoot)
$destination = Join-Path $root $Name
$drivePath = Join-Path $destination "$Name.vhdx"
if (Get-VM | Where-Object Name -EQ $Name) { throw "Bu isimle VM zaten var: $Name" }
if (Test-Path -LiteralPath $destination) { throw "VM klasörü zaten var: $destination" }

$description = "Gen 2, $Vcpu vCPU, $MemoryGB GB RAM, $DiskGB GB dinamik VHDX, switch $SwitchName"
if (-not $PSCmdlet.ShouldProcess($Name, $description)) { return }

[IO.Directory]::CreateDirectory($destination) | Out-Null
$vm = New-VM -Name $Name -Generation 2 -MemoryStartupBytes ($MemoryGB * 1GB) -Path $root `
    -NewVHDPath $drivePath -NewVHDSizeBytes ($DiskGB * 1GB) -SwitchName $SwitchName
Set-VMProcessor -VM $vm -Count $Vcpu
Set-VMMemory -VM $vm -DynamicMemoryEnabled $false
Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate 'MicrosoftWindows'
Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
Enable-VMTPM -VM $vm

$dvd = Get-VMDvdDrive -VM $vm | Select-Object -First 1
if ($null -eq $dvd) {
    $dvd = Add-VMDvdDrive -VM $vm -Path $iso.FullName -Passthru
}
else {
    Set-VMDvdDrive -VMDvdDrive $dvd -Path $iso.FullName
    $dvd = Get-VMDvdDrive -VM $vm | Select-Object -First 1
}
Set-VMFirmware -VM $vm -FirstBootDevice $dvd

if ($Start) { Start-VM -VM $vm }
$vm | Select-Object Name, Id, Generation, State
Get-VHD -Path $drivePath | Select-Object Path, VhdType, Size, FileSize
