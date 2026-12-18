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
    # Handle-bound Temp temizlik yardimcisi (PS 5.1 Add-Type/C# 5 ve PS 7 uyumlu). Tek seferlik derlenir.
    if ($null -ne ('WinForge.V1.SafeTempTree' -as [type])) { return }
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace WinForge.V1
{
    public sealed class TempCleanResult
    {
        public bool RootRejected;
        public string RootReason = "";
        public int Deleted;
        public long FreedBytes;
        public int Rejected;
        public int Errors;
        public int SkippedReparse;
        public int SkippedDirectories;
        public List<string> Messages = new List<string>();
        internal void Note(string m) { if (Messages.Count < 200) Messages.Add(m); }
    }

    // Kapsam metin onekine degil handle zincirine baglidir:
    //  - Kok, FILE_SHARE_DELETE OLMADAN acilir ve tum islem boyunca acik tutulur (yeniden adlandirilamaz/silinemez);
    //    kok handle'inin gercek yolu sozcuksel uzun yola esit olmali (kok veya ust dizinlerde reparse yok).
    //  - Dizin icerigi handle uzerinden listelenir; her alt dizin/dosya UST DIZIN HANDLE'INA GORE (NtCreateFile
    //    RootDirectory) FILE_OPEN_REPARSE_POINT ile acilir. Alt dizin handle'lari da FILE_SHARE_DELETE olmadan acik
    //    tutulur. Reparse point'ler izlenmez; hacim seri numarasi kokunkiyle ayni olmali.
    //  - Silme, dogrulanan ayni dosya handle'i ile yapilir (SetFileInformationByHandle).
    public static class SafeTempTree
    {
        const uint DELETE = 0x00010000;
        const uint SYNCHRONIZE = 0x00100000;
        const uint FILE_LIST_DIRECTORY = 0x0001;
        const uint FILE_READ_ATTRIBUTES = 0x0080;
        const uint FILE_SHARE_READ = 0x1, FILE_SHARE_WRITE = 0x2, FILE_SHARE_DELETE = 0x4;
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;
        const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
        const uint FILE_ATTRIBUTE_DIRECTORY = 0x10;
        const uint FILE_ATTRIBUTE_REPARSE_POINT = 0x400;
        const uint FILE_OPEN = 1;
        const uint FILE_DIRECTORY_FILE = 0x1;
        const uint FILE_SYNCHRONOUS_IO_NONALERT = 0x20;
        const uint FILE_NON_DIRECTORY_FILE = 0x40;
        const uint FILE_OPEN_REPARSE_POINT = 0x00200000;
        const int FileDispositionInfo = 4;
        const int FileFullDirectoryInfo = 14;
        const int FileFullDirectoryRestartInfo = 15;
        const int FileDispositionInfoEx = 21;
        const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
        const uint FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;
        const int ERROR_NO_MORE_FILES = 18;
        const int ERROR_INVALID_PARAMETER = 87;
        const int MaxDepth = 64;

        [StructLayout(LayoutKind.Sequential)]
        struct BY_HANDLE_FILE_INFORMATION
        {
            public uint FileAttributes;
            public uint CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
            public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct UNICODE_STRING { public ushort Length; public ushort MaximumLength; public IntPtr Buffer; }

        [StructLayout(LayoutKind.Sequential)]
        struct OBJECT_ATTRIBUTES
        {
            public int Length; public IntPtr RootDirectory; public IntPtr ObjectName; public uint Attributes;
            public IntPtr SecurityDescriptor; public IntPtr SecurityQualityOfService;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct IO_STATUS_BLOCK { public IntPtr Status; public IntPtr Information; }

        struct Entry { public string Name; public uint Attributes; public long LastWrite; }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(SafeFileHandle h, out BY_HANDLE_FILE_INFORMATION info);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandleEx(SafeFileHandle h, int cls, IntPtr buffer, uint size);
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetFileInformationByHandle(SafeFileHandle h, int cls, ref uint info, uint size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandleW(SafeFileHandle h, StringBuilder buf, uint size, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetLongPathNameW(string shortPath, StringBuilder buf, uint size);
        [DllImport("ntdll.dll")]
        static extern int NtCreateFile(out SafeFileHandle handle, uint access, ref OBJECT_ATTRIBUTES oa, out IO_STATUS_BLOCK iosb,
            IntPtr allocationSize, uint fileAttributes, uint share, uint disposition, uint options, IntPtr eaBuffer, uint eaLength);
        [DllImport("ntdll.dll")]
        static extern uint RtlNtStatusToDosError(int status);

        static string StripPrefix(string p)
        {
            if (p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal)) return @"\\" + p.Substring(8);
            if (p.StartsWith(@"\\?\", StringComparison.Ordinal)) return p.Substring(4);
            return p;
        }

        static string FinalPath(SafeFileHandle h)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n > sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0); }
            if (n == 0) return null;
            return StripPrefix(sb.ToString()).TrimEnd('\\');
        }

        static string LongPath(string path)
        {
            StringBuilder sb = new StringBuilder(1024);
            uint n = GetLongPathNameW(path, sb, (uint)sb.Capacity);
            if (n > sb.Capacity) { sb = new StringBuilder((int)n + 1); n = GetLongPathNameW(path, sb, (uint)sb.Capacity); }
            if (n == 0) return null;
            return sb.ToString().TrimEnd('\\');
        }

        static int OpenRelative(SafeFileHandle parent, string name, uint access, uint share, uint options, out SafeFileHandle handle)
        {
            handle = null;
            if (string.IsNullOrEmpty(name) || name.IndexOf('\\') >= 0 || name.IndexOf('/') >= 0 || name.IndexOf(':') >= 0 ||
                name == "." || name == ".." || name.Length > 32000) return ERROR_INVALID_PARAMETER;
            bool added = false;
            IntPtr nameBuffer = IntPtr.Zero, unicodeString = IntPtr.Zero;
            try
            {
                parent.DangerousAddRef(ref added);
                nameBuffer = Marshal.StringToHGlobalUni(name);
                UNICODE_STRING us = new UNICODE_STRING();
                us.Length = (ushort)(name.Length * 2); us.MaximumLength = (ushort)(name.Length * 2 + 2); us.Buffer = nameBuffer;
                unicodeString = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(UNICODE_STRING)));
                Marshal.StructureToPtr(us, unicodeString, false);
                OBJECT_ATTRIBUTES oa = new OBJECT_ATTRIBUTES();
                oa.Length = Marshal.SizeOf(typeof(OBJECT_ATTRIBUTES));
                oa.RootDirectory = parent.DangerousGetHandle();
                oa.ObjectName = unicodeString;
                oa.Attributes = 0; // tam ad eslesmesi (NTFS harf duyarli dizinlerle uyumlu); ad listelemeden gelir
                IO_STATUS_BLOCK iosb;
                int status = NtCreateFile(out handle, access | SYNCHRONIZE, ref oa, out iosb, IntPtr.Zero, 0, share, FILE_OPEN,
                    options | FILE_OPEN_REPARSE_POINT | FILE_SYNCHRONOUS_IO_NONALERT, IntPtr.Zero, 0);
                if (status < 0)
                {
                    if (handle != null) handle.Dispose();
                    handle = null;
                    return (int)RtlNtStatusToDosError(status);
                }
                return 0;
            }
            finally
            {
                if (unicodeString != IntPtr.Zero) Marshal.FreeHGlobal(unicodeString);
                if (nameBuffer != IntPtr.Zero) Marshal.FreeHGlobal(nameBuffer);
                if (added) parent.DangerousRelease();
            }
        }

        static List<Entry> List(SafeFileHandle dir, out int error)
        {
            List<Entry> list = new List<Entry>();
            error = 0;
            const int size = 64 * 1024;
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                int cls = FileFullDirectoryRestartInfo;
                while (true)
                {
                    if (!GetFileInformationByHandleEx(dir, cls, buffer, size))
                    {
                        int e = Marshal.GetLastWin32Error();
                        if (e != ERROR_NO_MORE_FILES) error = e;
                        break;
                    }
                    cls = FileFullDirectoryInfo;
                    int offset = 0;
                    while (true)
                    {
                        int next = Marshal.ReadInt32(buffer, offset);
                        long lastWrite = Marshal.ReadInt64(buffer, offset + 24);
                        uint attributes = (uint)Marshal.ReadInt32(buffer, offset + 56);
                        int nameBytes = Marshal.ReadInt32(buffer, offset + 60);
                        string name = Marshal.PtrToStringUni(new IntPtr(buffer.ToInt64() + offset + 68), nameBytes / 2);
                        if (name != "." && name != "..")
                        {
                            Entry en = new Entry(); en.Name = name; en.Attributes = attributes; en.LastWrite = lastWrite;
                            list.Add(en);
                        }
                        if (next == 0) break;
                        offset += next;
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
            return list;
        }

        public static TempCleanResult Clean(string root, long cutoffFileTimeUtc)
        {
            return Clean(root, cutoffFileTimeUtc, null);
        }

        // beforeDelete: yalniz testler icin; silinecek dosyanin goruntu yolu ile, silmeden hemen once cagrilir.
        public static TempCleanResult Clean(string root, long cutoffFileTimeUtc, Action<string> beforeDelete)
        {
            TempCleanResult r = new TempCleanResult();
            string lexical = null;
            try { lexical = LongPath(System.IO.Path.GetFullPath(root)); } catch (Exception) { lexical = null; }
            if (lexical == null) { r.RootRejected = true; r.RootReason = "Kok cozumlenemedi"; return r; }

            using (SafeFileHandle rootHandle = CreateFileW(lexical, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES | SYNCHRONIZE,
                FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, IntPtr.Zero))
            {
                if (rootHandle.IsInvalid)
                {
                    r.RootRejected = true; r.RootReason = "Kok acilamadi (Win32 " + Marshal.GetLastWin32Error() + ")"; return r;
                }
                BY_HANDLE_FILE_INFORMATION info;
                if (!GetFileInformationByHandle(rootHandle, out info)) { r.RootRejected = true; r.RootReason = "Kok bilgisi okunamadi"; return r; }
                if ((info.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0 || (info.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0)
                {
                    r.RootRejected = true; r.RootReason = "Kok reparse point veya dizin degil"; return r;
                }
                string real = FinalPath(rootHandle);
                if (real == null || !string.Equals(real, lexical, StringComparison.OrdinalIgnoreCase))
                {
                    r.RootRejected = true; r.RootReason = "Kok veya bir ust dizini reparse point (gercek yol farkli)"; return r;
                }
                Walk(rootHandle, lexical, info.VolumeSerialNumber, cutoffFileTimeUtc, beforeDelete, 0, r);
            }
            return r;
        }

        static void Walk(SafeFileHandle dir, string display, uint volume, long cutoff, Action<string> beforeDelete, int depth, TempCleanResult r)
        {
            int listError;
            List<Entry> entries = List(dir, out listError);
            if (listError != 0) { r.SkippedDirectories++; r.Note("Listelenemedi (Win32 " + listError + "): " + display); }

            foreach (Entry en in entries)
            {
                string childDisplay = display + "\\" + en.Name;
                if ((en.Attributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) { r.SkippedReparse++; continue; }
                if ((en.Attributes & FILE_ATTRIBUTE_DIRECTORY) != 0)
                {
                    if (depth + 1 > MaxDepth) { r.SkippedDirectories++; r.Note("Derinlik siniri: " + childDisplay); continue; }
                    SafeFileHandle sub;
                    int e = OpenRelative(dir, en.Name, FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE, FILE_DIRECTORY_FILE, out sub);
                    if (e != 0) { r.SkippedDirectories++; r.Note("Dizin acilamadi (Win32 " + e + "): " + childDisplay); continue; }
                    using (sub)
                    {
                        BY_HANDLE_FILE_INFORMATION si;
                        if (!GetFileInformationByHandle(sub, out si)) { r.SkippedDirectories++; continue; }
                        if ((si.FileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) != 0) { r.SkippedReparse++; continue; }
                        if ((si.FileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0 || si.VolumeSerialNumber != volume)
                        {
                            r.Rejected++; r.Note("Dizin kimligi dogrulanamadi: " + childDisplay); continue;
                        }
                        Walk(sub, childDisplay, volume, cutoff, beforeDelete, depth + 1, r);
                    }
                    continue;
                }
                if (en.LastWrite >= cutoff) continue;
                DeleteChild(dir, en.Name, childDisplay, volume, cutoff, beforeDelete, r);
            }
        }

        static void DeleteChild(SafeFileHandle dir, string name, string display, uint volume, long cutoff, Action<string> beforeDelete, TempCleanResult r)
        {
            if (beforeDelete != null)
            {
                try { beforeDelete(display); } catch (Exception ex) { r.Note("beforeDelete: " + ex.Message); }
            }
            SafeFileHandle h;
            int e = OpenRelative(dir, name, DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, FILE_NON_DIRECTORY_FILE, out h);
            if (e != 0) { r.Errors++; r.Note("Acilamadi (Win32 " + e + "): " + display); return; }
            using (h)
            {
                BY_HANDLE_FILE_INFORMATION fi;
                if (!GetFileInformationByHandle(h, out fi)) { r.Errors++; return; }
                if ((fi.FileAttributes & (FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_DIRECTORY)) != 0 || fi.VolumeSerialNumber != volume)
                {
                    r.Rejected++; r.Note("Reddedildi (reparse/dizin/hacim): " + display); return;
                }
                long lastWrite = ((long)fi.WriteHigh << 32) | fi.WriteLow;
                if (lastWrite >= cutoff) return;
                long size = ((long)fi.FileSizeHigh << 32) | fi.FileSizeLow;

                uint flags = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
                bool ok = SetFileInformationByHandle(h, FileDispositionInfoEx, ref flags, 4);
                if (!ok)
                {
                    int err = Marshal.GetLastWin32Error();
                    if (err != ERROR_INVALID_PARAMETER) { r.Errors++; r.Note("Silinemedi (Win32 " + err + "): " + display); return; }
                    uint del = 1; // eski surumler: FILE_DISPOSITION_INFO { BOOLEAN DeleteFile }
                    if (!SetFileInformationByHandle(h, FileDispositionInfo, ref del, 4))
                    {
                        r.Errors++; r.Note("Silinemedi (Win32 " + Marshal.GetLastWin32Error() + "): " + display); return;
                    }
                }
                r.Deleted++;
                r.FreedBytes += size;
            }
        }
    }
}
'@
}

function Invoke-WFTempTreeClean {
    # Kok altindaki eski dosyalari handle zinciriyle siler (bkz. WinForge.V1.SafeTempTree). Donus: TempCleanResult.
    param(
        [Parameter(Mandatory = $true)][string]$RootPath,
        [Parameter(Mandatory = $true)][datetime]$Cutoff,
        [System.Action[string]]$BeforeDelete = $null
    )
    Initialize-WFSafeTempDelete
    return [WinForge.V1.SafeTempTree]::Clean($RootPath, $Cutoff.ToUniversalTime().ToFileTimeUtc(), $BeforeDelete)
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
            $r = Invoke-WFTempTreeClean -RootPath $target.Path -Cutoff $cutoff
            if ($r.RootRejected) {
                Write-Host "    Guvenlik icin atlaniyor: $($r.RootReason)" -ForegroundColor Yellow
                Write-WFLog -Message "Temp kok dizini reddedildi ($($r.RootReason)): $($target.Path)" -Level 'WARN' -Source 'Maintenance'
                continue
            }
            if ($r.SkippedReparse -gt 0) {
                Write-WFLog -Message "Temp temizlik: $($r.SkippedReparse) reparse point izlenmeden atlandi ($($target.Path))." -Level 'INFO' -Source 'Maintenance'
            }
            foreach ($m in $r.Messages) { Write-WFLog -Message "Temp temizlik: $m" -Level 'WARN' -Source 'Maintenance' }

            $totalFreed    += $r.FreedBytes
            $totalDeleted  += $r.Deleted
            $totalErrors   += $r.Errors
            $totalRejected += $r.Rejected

            $freedMB = [math]::Round($r.FreedBytes / 1MB, 1)
            Write-Host "    Tamamlandi. Silinen: $($r.Deleted) dosya / Kazanilan: $freedMB MB" -ForegroundColor Green
        } catch {
            Write-WFLog -Message "Clear-WFTempFiles hatasi ($($target.Path)): $($_.Exception.Message)" -Level 'ERROR' -Source 'Maintenance'
            Write-Host "    Hata: $($_.Exception.Message)" -ForegroundColor Red
        }
    }

    if ($totalRejected -gt 0) {
        Write-Host "  Uyari: $totalRejected oge guvenlik denetimi nedeniyle silinmedi." -ForegroundColor Yellow
    }
    if ($totalErrors -gt 0) {
        Write-Host "  Not: $totalErrors dosya kullanimda oldugu icin silinemedi (normal)." -ForegroundColor DarkGray
    }
    Write-WFLog -Message "Temp temizlik: $totalDeleted silindi, $totalErrors atlanik, $totalRejected reddedildi, $([math]::Round($totalFreed/1MB,1)) MB kazanildi." -Level 'INFO' -Source 'Maintenance'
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
