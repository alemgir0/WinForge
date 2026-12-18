#
# WinForge v1.1 - modules/Invoke-Maintenance.ps1
# Dot-sourced by WinForge.ps1
# Exports: Show-MaintenanceMenu
#
# KAPSAMLI TEMIZLIK POLITIKASI:
# - Prefetch temizlenmez (Windows boot performansini etkiler)
# - SoftwareDistribution\Download temizlenmez (aktif WU sureci bozulabilir)
# - Yalnizca $env:TEMP ve $env:SystemRoot\Temp hedeflenir
# - SFC/DISM kullanici onayiyla calisir
#

Set-StrictMode -Version 2.0

# ================================================================
# GOREV: Gecici Dosya Temizligi
# ================================================================

function Initialize-WFSafeTempDelete {
    # Handle-bound silme yardimcisi (PS 5.1 Add-Type/C# 5 ve PS 7 uyumlu). Tek seferlik derlenir.
    if ($null -ne ('WinForge.V1.SafeTempDelete' -as [type])) { return }
    Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.V1
{
    public static class SafeTempDelete
    {
        const uint DELETE = 0x00010000;
        const uint FILE_READ_ATTRIBUTES = 0x0080;
        const uint SHARE_ALL = 0x7;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const int FileAttributeTagInfo = 9;
        const int FileDispositionInfo = 4;
        const int FileDispositionInfoEx = 21;
        const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
        const uint FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;
        const int ERROR_INVALID_PARAMETER = 87;

        [StructLayout(LayoutKind.Sequential)]
        struct FILE_ATTRIBUTE_TAG_INFO { public uint FileAttributes; public uint ReparseTag; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref uint info, uint size);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, uint size, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetLongPathNameW(string shortPath, StringBuilder buf, uint size);

        static string StripPrefix(string p)
        {
            if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + p.Substring(8);
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p.Substring(4);
            return p;
        }

        static SafeFileHandle Open(string path, uint access, bool directory)
        {
            uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (directory ? FILE_FLAG_BACKUP_SEMANTICS : 0u);
            SafeFileHandle h = CreateFileW(path, access, SHARE_ALL, IntPtr.Zero, OPEN_EXISTING, flags, IntPtr.Zero);
            if (h.IsInvalid) { int e = Marshal.GetLastWin32Error(); h.Dispose(); throw new Win32Exception(e, "CreateFileW: " + path); }
            return h;
        }

        static uint Attributes(SafeFileHandle h)
        {
            FILE_ATTRIBUTE_TAG_INFO info;
            if (!GetFileInformationByHandleEx(h, FileAttributeTagInfo, out info, (uint)Marshal.SizeOf(typeof(FILE_ATTRIBUTE_TAG_INFO))))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "GetFileInformationByHandleEx");
            return info.FileAttributes;
        }

        static string FinalPath(SafeFileHandle h)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n > sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); }
            if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetFinalPathNameByHandleW");
            return StripPrefix(sb.ToString()).TrimEnd('\\');
        }

        static string LongPath(string path)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetLongPathNameW(path, sb, (uint)sb.Capacity);
            if (n > sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetLongPathNameW(path, sb, (uint)sb.Capacity); }
            if (n == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetLongPathNameW: " + path);
            return sb.ToString().TrimEnd('\\');
        }

        // Returns the verified canonical root, or null when the root itself or ANY ancestor up to the volume
        // root is a reparse point (junction/symlink/mount point): the real path of the opened root handle must
        // equal the lexical long path.
        public static string ResolveVerifiedRoot(string root)
        {
            string lexical = LongPath(System.IO.Path.GetFullPath(root));
            using (SafeFileHandle h = Open(lexical, FILE_READ_ATTRIBUTES, true))
            {
                uint a = Attributes(h);
                if ((a & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || (a & FILE_ATTRIBUTE_DIRECTORY) == 0) return null;
                string real = FinalPath(h);
                return string.Equals(real, lexical, StringComparison.OrdinalIgnoreCase) ? real : null;
            }
        }

        // Opens the file itself (never its reparse target), verifies through the SAME handle that it is a plain
        // file whose real path is strictly under verifiedRoot, then deletes it through that handle. Returns:
        // 0 deleted; -1 rejected (reparse/outside root/directory); otherwise the Win32 error code.
        public static int DeleteFileUnderRoot(string verifiedRoot, string path, out long size)
        {
            size = 0;
            SafeFileHandle h;
            try { h = Open(path, DELETE | FILE_READ_ATTRIBUTES, false); }
            catch (Win32Exception ex) { return ex.NativeErrorCode; }
            using (h)
            {
                try
                {
                    uint a = Attributes(h);
                    if ((a & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0) return -1;
                    string real = FinalPath(h);
                    if (!real.StartsWith(verifiedRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)) return -1;
                    try { size = new System.IO.FileInfo(real).Length; } catch { size = 0; }

                    uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
                    if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, 4)) return 0;
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_INVALID_PARAMETER) return err;
                    uint del = 1; // older builds: FILE_DISPOSITION_INFO { BOOLEAN DeleteFile }
                    if (SetFileInformationByHandle(h, FileDispositionInfo, ref del, 4)) return 0;
                    return Marshal.GetLastWin32Error();
                }
                catch (Win32Exception ex) { return ex.NativeErrorCode; }
            }
        }
    }
}
'@
}

function Get-WFTempCandidateFiles {
    # Kok altindaki eski dosyalari reparse point (junction/symlink) IZLEMEDEN listeler.
    # Kok dizinin kendisi ve volume kokune kadar TUM ust bilesenleri dogrulanir: kok handle'inin gercek yolu
    # (GetFinalPathNameByHandle) sozcuksel uzun yola esit degilse kok reddedilir (RootRejected).
    # Reparse point dizin/dosyalar atlanir ve sayilir; kok disina cikan yol kabul edilmez.
    param(
        [Parameter(Mandatory = $true)][string]$RootPath,
        [Parameter(Mandatory = $true)][datetime]$Cutoff
    )

    Initialize-WFSafeTempDelete
    $reparse = [System.IO.FileAttributes]::ReparsePoint
    $files = New-Object System.Collections.Generic.List[System.IO.FileInfo]
    $skipped = 0

    $verifiedRoot = $null
    try { $verifiedRoot = [WinForge.V1.SafeTempDelete]::ResolveVerifiedRoot($RootPath) } catch { $verifiedRoot = $null }
    if ($null -eq $verifiedRoot) {
        return [pscustomobject]@{ Files = @(); SkippedReparse = 1; RootRejected = $true; VerifiedRoot = $null }
    }
    $rootPrefix = $verifiedRoot + '\'

    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push($verifiedRoot)
    while ($stack.Count -gt 0) {
        $dir = $stack.Pop()
        $children = @(Get-ChildItem -LiteralPath $dir -Force -ErrorAction SilentlyContinue)
        foreach ($child in $children) {
            if (($child.Attributes -band $reparse) -ne 0) { $skipped++; continue }
            if (-not $child.FullName.StartsWith($rootPrefix, [System.StringComparison]::OrdinalIgnoreCase)) { $skipped++; continue }
            if ($child.PSIsContainer) { $stack.Push($child.FullName); continue }
            if ($child.LastWriteTime -lt $Cutoff) { $files.Add($child) }
        }
    }

    return [pscustomobject]@{ Files = $files.ToArray(); SkippedReparse = $skipped; RootRejected = $false; VerifiedRoot = $verifiedRoot }
}

function Remove-WFTempFileSafe {
    # Ayri yol cozumleyen Remove-Item yerine: dosya FILE_FLAG_OPEN_REPARSE_POINT ile acilir, AYNI handle uzerinden
    # reparse olmadigi ve gercek yolunun dogrulanmis kok altinda oldugu kontrol edilir, silme de o handle ile yapilir.
    # Listeleme ile silme arasinda bir ust dizin junction'a cevrilse bile kok disindaki dosya silinemez.
    # Donus: @{ Status = 'Deleted' | 'Rejected' | 'Error'; Size; Win32Error }
    param(
        [Parameter(Mandatory = $true)][string]$VerifiedRoot,
        [Parameter(Mandatory = $true)][string]$FilePath
    )
    Initialize-WFSafeTempDelete
    $size = [long]0
    $code = [WinForge.V1.SafeTempDelete]::DeleteFileUnderRoot($VerifiedRoot, $FilePath, [ref]$size)
    if ($code -eq 0) { return [pscustomobject]@{ Status = 'Deleted'; Size = $size; Win32Error = 0 } }
    if ($code -eq -1) { return [pscustomobject]@{ Status = 'Rejected'; Size = 0; Win32Error = 0 } }
    return [pscustomobject]@{ Status = 'Error'; Size = 0; Win32Error = $code }
}

function Clear-WFTempFiles {
    param([object[]]$Targets)

    $targets = if ($PSBoundParameters.ContainsKey('Targets')) { $Targets } else { @(
        [ordered]@{ Label = 'Kullanici Temp'; Path = $env:TEMP }
        [ordered]@{ Label = 'Sistem Temp';    Path = "$env:SystemRoot\Temp" }
    ) }

    $olderThanDays = 7
    $cutoff        = (Get-Date).AddDays(-$olderThanDays)
    $totalFreed    = [long]0
    $totalDeleted  = 0
    $totalErrors   = 0
    $totalRejected = 0

    Write-Host ''
    Write-Host "  $olderThanDays gunden eski gecici dosyalar hedefleniyor..." -ForegroundColor DarkGray
    Write-Host ''

    foreach ($target in $targets) {
        if (-not (Test-Path -LiteralPath $target.Path)) {
            Write-Host "  $($target.Label): Dizin bulunamadi, atlaniyor." -ForegroundColor DarkGray
            continue
        }

        Write-Host "  $($target.Label): $($target.Path)" -ForegroundColor Cyan

        try {
            $scan = Get-WFTempCandidateFiles -RootPath $target.Path -Cutoff $cutoff
            if ($scan.RootRejected) {
                Write-Host '    Dizin veya bir ust dizini reparse point (junction/symlink); guvenlik icin atlaniyor.' -ForegroundColor Yellow
                Write-WFLog -Message "Temp kok dizini veya ust dizini reparse point, atlandi: $($target.Path)" -Level 'WARN' -Source 'Maintenance'
                continue
            }
            if ($scan.SkippedReparse -gt 0) {
                Write-WFLog -Message "Temp temizlik: $($scan.SkippedReparse) reparse point izlenmeden atlandi ($($target.Path))." -Level 'INFO' -Source 'Maintenance'
            }
            $files = $scan.Files

            $fileCount = @($files).Count
            if ($fileCount -eq 0) {
                Write-Host '    Silinecek dosya bulunamadi.' -ForegroundColor DarkGray
                continue
            }

            Write-Host "    $fileCount dosya bulundu, siliniyor..." -ForegroundColor DarkGray

            foreach ($file in $files) {
                $r = Remove-WFTempFileSafe -VerifiedRoot $scan.VerifiedRoot -FilePath $file.FullName
                switch ($r.Status) {
                    'Deleted' {
                        $totalFreed += $r.Size
                        $totalDeleted++
                    }
                    'Rejected' {
                        $totalRejected++
                        Write-WFLog -Message "Temp silme reddedildi (reparse veya kok disi gercek yol): $($file.FullName)" -Level 'WARN' -Source 'Maintenance'
                    }
                    default {
                        $totalErrors++
                        Write-WFLog -Message "Temp silme hatasi: $($file.FullName) - Win32 $($r.Win32Error)" -Level 'WARN' -Source 'Maintenance'
                    }
                }
            }

            $freedMB = [math]::Round($totalFreed / 1MB, 1)
            Write-Host "    Tamamlandi. Silinen: $totalDeleted dosya / Kazanilan: $freedMB MB" -ForegroundColor Green

        } catch {
            Write-WFLog -Message "Clear-WFTempFiles hatasi ($($target.Path)): $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
            Write-Host "    Hata: $($_.Exception.Message)" -ForegroundColor Red
        }
    }

    if ($totalRejected -gt 0) {
        Write-Host "  Uyari: $totalRejected dosya guvenlik denetimi nedeniyle silinmedi (reparse point)." -ForegroundColor Yellow
    }
    if ($totalErrors -gt 0) {
        Write-Host "  Not: $totalErrors dosya kullanimda oldugu icin silinemedi (normal)." -ForegroundColor DarkGray
        Write-WFLog -Message "Temp temizlik: $totalDeleted silindi, $totalErrors atlanik, $([math]::Round($totalFreed/1MB,1)) MB kazanildi." -Level 'INFO' -Source 'Maintenance'
    }
}

# ================================================================
# GOREV: Uygulama Guncelleme (winget)
# ================================================================

function Update-WFWingetApps {
    if (-not $Script:WF_Preflight.HasWinget) {
        Write-WFStatus -Message 'winget bulunamadi. Guncelleme yapilamiyor.' -Type Warn
        return
    }

    Write-Host ''
    Write-Host '  Tum uygulamalar guncelleniyor (winget upgrade --all)...' -ForegroundColor Cyan
    Write-Host '  Bu islem uygulamalarin sayisina gore uzun surebilir.' -ForegroundColor DarkGray
    Write-Host ''
    Write-WFLog -Message 'winget upgrade --all baslatildi.' -Level 'INFO' -Source 'Maintenance'

    try {
        # winget upgrade --all dogrudan konsola yazar; -NoNewWindow ile ayni pencerede calisir
        $proc = Start-Process -FilePath 'winget.exe' `
                              -ArgumentList @('upgrade', '--all', '--silent',
                                              '--accept-package-agreements',
                                              '--accept-source-agreements',
                                              '--disable-interactivity') `
                              -Wait -NoNewWindow -PassThru -ErrorAction Stop

        $exitCode = $proc.ExitCode
        if ($exitCode -eq 0) {
            Write-Host ''
            Write-WFStatus -Message 'Uygulama guncellemesi tamamlandi.' -Type OK
            Write-WFLog -Message "winget upgrade --all tamamlandi. Cikis: $exitCode" -Level 'OK' -Source 'Maintenance'
        } else {
            Write-Host ''
            Write-WFStatus -Message "Guncelleme bazi hatayla bitti. Cikis kodu: $exitCode" -Type Warn
            Write-WFLog -Message "winget upgrade --all bitti. Cikis: $exitCode" -Level 'WARN' -Source 'Maintenance'
        }
    } catch {
        Write-WFStatus -Message "winget calistirilamadi: $($_.Exception.Message)" -Type Error
        Write-WFLog -Message "winget upgrade istisnasi: $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
    }
}

# ================================================================
# GOREV: Disk Temizleme
# ================================================================

function Invoke-WFDiskCleanup {
    Write-Host ''
    Write-Host '  Windows Disk Temizleme aracı baslatiliyor...' -ForegroundColor Cyan
    Write-Host '  Not: Onceden /sageset:1 yapilmamissa minimal temizlik yapar.' -ForegroundColor DarkGray
    Write-Host ''
    Write-WFLog -Message 'cleanmgr.exe /sagerun:1 baslatildi.' -Level 'INFO' -Source 'Maintenance'

    try {
        $proc = Start-Process -FilePath 'cleanmgr.exe' -ArgumentList '/sagerun:1' `
                              -Wait -PassThru -ErrorAction Stop

        Write-WFLog -Message "cleanmgr.exe tamamlandi. Cikis: $($proc.ExitCode)" -Level 'INFO' -Source 'Maintenance'
        Write-WFStatus -Message 'Disk Temizleme tamamlandi.' -Type OK
    } catch {
        Write-WFStatus -Message "cleanmgr.exe calistirilamadi: $($_.Exception.Message)" -Type Error
        Write-WFLog -Message "cleanmgr.exe istisnasi: $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
    }
}

# ================================================================
# GOREV: Sistem Dosyasi Kontrolu (SFC)
# ================================================================

function Invoke-WFSFC {
    Write-Host ''
    Write-Host '  System File Checker baslatiliyor (sfc /scannow)...' -ForegroundColor Cyan
    Write-Host '  Bu islem 10-20 dakika surebilir. Lutfen bekleyin.' -ForegroundColor DarkGray
    Write-Host ''
    Write-WFLog -Message 'sfc /scannow baslatildi.' -Level 'INFO' -Source 'Maintenance'

    try {
        # SFC konsola dogrudan yazar; -NoNewWindow ile ayni pencerede gorunur
        $proc = Start-Process -FilePath 'sfc.exe' -ArgumentList '/scannow' `
                              -Wait -NoNewWindow -PassThru -ErrorAction Stop

        $exitCode = $proc.ExitCode
        Write-Host ''
        Write-WFLog -Message "sfc /scannow tamamlandi. Cikis: $exitCode" -Level 'INFO' -Source 'Maintenance'

        if ($exitCode -eq 0) {
            Write-WFStatus -Message 'SFC taramasi tamamlandi.' -Type OK
        } else {
            Write-WFStatus -Message "SFC hata kodu: $exitCode. Ayrintili log: $env:SystemRoot\Logs\CBS\CBS.log" -Type Warn
        }
        Write-Host '  Detayli log: %SystemRoot%\Logs\CBS\CBS.log' -ForegroundColor DarkGray
    } catch {
        Write-WFStatus -Message "sfc.exe calistirilamadi: $($_.Exception.Message)" -Type Error
        Write-WFLog -Message "sfc.exe istisnasi: $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
    }
}

# ================================================================
# GOREV: DISM Onarimi
# ================================================================

function Invoke-WFDISM {
    Write-Host ''
    Write-Host '  DISM sistem onarimi baslatiliyor...' -ForegroundColor Cyan
    Write-Host '  DISM /Online /Cleanup-Image /RestoreHealth' -ForegroundColor DarkGray
    Write-Host '  Bu islem 15-30 dakika surebilir. Internet gerektirebilir.' -ForegroundColor DarkGray
    Write-Host ''
    Write-WFLog -Message 'DISM RestoreHealth baslatildi.' -Level 'INFO' -Source 'Maintenance'

    try {
        $proc = Start-Process -FilePath 'DISM.exe' `
                              -ArgumentList @('/Online', '/Cleanup-Image', '/RestoreHealth') `
                              -Wait -NoNewWindow -PassThru -ErrorAction Stop

        $exitCode = $proc.ExitCode
        Write-Host ''
        Write-WFLog -Message "DISM tamamlandi. Cikis: $exitCode" -Level 'INFO' -Source 'Maintenance'

        if ($exitCode -eq 0) {
            Write-WFStatus -Message 'DISM onarimi basariyla tamamlandi.' -Type OK
        } elseif ($exitCode -eq 3010) {
            Write-WFStatus -Message 'DISM tamamlandi. Yeniden baslatma onerilir.' -Type Warn
            $Script:WF_RebootRecommended = $true
        } else {
            Write-WFStatus -Message "DISM hata kodu: $exitCode" -Type Error
        }
    } catch {
        Write-WFStatus -Message "DISM.exe calistirilamadi: $($_.Exception.Message)" -Type Error
        Write-WFLog -Message "DISM istisnasi: $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
    }
}

# ================================================================
# GOREV: Eski WinForge Loglarini Temizle
# ================================================================

function Clear-WFOldLogs {
    $maxAgeDays = 30
    $cutoff     = (Get-Date).AddDays(-$maxAgeDays)
    $deleted    = 0

    try {
        $oldLogs = Get-ChildItem -LiteralPath $Script:WF_LogDir -Filter 'WinForge_*.log' -File -ErrorAction SilentlyContinue |
                   Where-Object { $_.LastWriteTime -lt $cutoff }

        foreach ($logFile in $oldLogs) {
            # Aktif oturum logu silinmez
            if ($logFile.FullName -eq $Script:WF_LogFile) { continue }
            try {
                Remove-Item -LiteralPath $logFile.FullName -Force -ErrorAction Stop
                $deleted++
                Write-WFLog -Message "Eski log silindi: $($logFile.Name)" -Level 'INFO' -Source 'Maintenance'
            } catch {
                Write-WFLog -Message "Log silinemedi: $($logFile.Name) - $($_.Exception.Message)" -Level 'WARN' -Source 'Maintenance'
            }
        }

        Write-WFStatus -Message "$deleted eski log dosyasi silindi ($maxAgeDays gun+)." -Type OK
    } catch {
        Write-WFStatus -Message "Log temizleme hatasi: $($_.Exception.Message)" -Type Error
    }
}

# ================================================================
# ANA MENU (Export)
# ================================================================

function Show-MaintenanceMenu {
    $running = $true

    while ($running) {
        Show-WFBanner
        Write-Host '  Bakim / Guncelleme' -ForegroundColor Cyan
        Write-WFSeparator -SepChar '-'
        Write-Host ''
        Write-Host '  [1]  Gecici Dosyalari Temizle' -ForegroundColor White
        Write-Host '  [2]  Uygulamalari Guncelle (winget)' -ForegroundColor White
        Write-Host '  [3]  Disk Temizleme (cleanmgr)' -ForegroundColor White
        Write-Host '  [4]  Sistem Dosyasi Kontrolu (SFC)' -ForegroundColor White
        Write-Host '  [5]  Sistem Onarimi (DISM)' -ForegroundColor White
        Write-Host '  [6]  Eski WinForge Loglarini Temizle' -ForegroundColor White
        Write-Host ''
        Write-Host '  [A]  Guvenli gorevleri calistir (1 + 6)' -ForegroundColor DarkCyan
        Write-Host ''
        Write-Host '  [0]  Ana Menu' -ForegroundColor DarkGray
        Write-Host ''

        $raw    = Read-Host '  Seciminiz'
        $choice = $raw.Trim().ToUpper()

        switch ($choice) {
            '1' {
                Clear-WFTempFiles
                Write-Host ''
                Read-Host '  Devam icin Enter''a basin'
            }
            '2' {
                if (-not $Script:WF_Preflight.HasWinget) {
                    Write-WFStatus -Message 'winget bulunamadi.' -Type Warn
                    Start-Sleep -Seconds 2
                } else {
                    Update-WFWingetApps
                    Write-Host ''
                    Read-Host '  Devam icin Enter''a basin'
                }
            }
            '3' {
                Invoke-WFDiskCleanup
                Write-Host ''
                Read-Host '  Devam icin Enter''a basin'
            }
            '4' {
                if (-not $Script:WF_Preflight.IsAdmin) {
                    Write-WFStatus -Message 'SFC icin admin yetkisi gerekiyor.' -Type Warn
                    Start-Sleep -Seconds 2
                } else {
                    Invoke-WFSFC
                    Write-Host ''
                    Read-Host '  Devam icin Enter''a basin'
                }
            }
            '5' {
                if (-not $Script:WF_Preflight.IsAdmin) {
                    Write-WFStatus -Message 'DISM icin admin yetkisi gerekiyor.' -Type Warn
                    Start-Sleep -Seconds 2
                } else {
                    $confirmed = Read-WFConfirmation -Prompt 'DISM RestoreHealth baslatilsin mi? (Internet gerektirebilir)'
                    if ($confirmed) {
                        Invoke-WFDISM
                        Write-Host ''
                        Read-Host '  Devam icin Enter''a basin'
                    }
                }
            }
            '6' {
                Clear-WFOldLogs
                Write-Host ''
                Read-Host '  Devam icin Enter''a basin'
            }
            'A' {
                Write-Host ''
                Write-Host '  Guvenli bakim gorevleri calistiriliyor...' -ForegroundColor Cyan
                Clear-WFTempFiles
                Write-Host ''
                Clear-WFOldLogs
                Write-Host ''
                Read-Host '  Tamamlandi. Devam icin Enter''a basin'
            }
            '0' { $running = $false }
            default {
                Write-WFStatus -Message 'Gecersiz secim.' -Type Warn
                Start-Sleep -Milliseconds 600
            }
        }
    }
}
