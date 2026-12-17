# WinForge v2 geliştirme VM’si

Paket, YAVUZ üzerindeki WinForge çalışma ağacını yeni bir Windows 11 x64 VM’ye taşır. Yerel Git geçmişi, indeks, açık dosya değişiklikleri, proje içindeki Codex ve Antigravity yapılandırması ve seçili test kanıtları birlikte aktarılır.

Varsayılan geliştirme VM’si **WinForge-Dev01**, **4 vCPU**, **8 GB RAM**, **100 GB dinamik disk**. Hyper-V üzerinde Gen 2, Secure Boot ve vTPM kullanılır. Kabul testleri için ayrılmış `w11` VM’sini ayrı tut. [Windows 11 VM gereksinimleri](https://learn.microsoft.com/windows/whats-new/windows-11-requirements#virtual-machine-support)

## 1. Hyper-V host üzerinde VM oluştur

Paketi `C:\WinForge-Setup` altına aç. Windows 11 x64 ISO dosyasını hazırla. **Yönetici Windows PowerShell** oturumunda mevcut switch adını gör ve aşağıdaki ISO ile switch değerlerini kendi hostuna göre yaz.

```powershell
$wfKit = 'C:\WinForge-Setup'
Get-VMSwitch | Select-Object Name, SwitchType
Get-ChildItem -LiteralPath $wfKit -Filter '*.ps1' -File |
    ForEach-Object { Unblock-File -LiteralPath $_.FullName }
& (Join-Path $wfKit 'New-WinForgeDevVM.ps1') -IsoPath 'D:\ISO\Win11.iso' -SwitchName 'Default Switch' -Start
vmconnect.exe localhost WinForge-Dev01
```

VM dosyaları Hyper-V’nin varsayılan konumuna yazılır. Başka bir SSD seçmek için VM oluşturma komutuna `-VmRoot 'D:\Hyper-V'` ekle. Windows kurulumunu tamamla, Windows Update’i çalıştır ve geliştirmede kullanacağın kullanıcıyla VM’de oturum aç. Antigravity terminal sandbox’ı Windows 11 24H2 ve Ağustos 2026 güncellemesi veya daha yeni bir sürüm gerektirir. Hazır bir Windows 11 geliştirme VM’si kullanıyorsan doğrudan aktarıma geç. [Microsoft Windows 11 ISO](https://www.microsoft.com/software-download/windows11) · [Antigravity Windows sandbox](https://antigravity.google/docs/sandbox/?tab=cli)

## 2. YAVUZ üzerinde workspace arşivini çıkar

WinForge’a yazan agent ve build/test işlemlerini duraklat. **PowerShell 7** oturumunda paketin açıldığı yolu kullan. YAVUZ aynı zamanda Hyper-V host ise PowerShell 7’yi yönetici olarak açıp kopyalama adımını da aynı oturumda çalıştırabilirsin.

```powershell
$wfKit = 'C:\WinForge-Setup'
Get-ChildItem -LiteralPath $wfKit -Filter '*.ps1' -File |
    ForEach-Object { Unblock-File -LiteralPath $_.FullName }
$wfTransfer = & (Join-Path $wfKit 'Move-WinForgeWorkspace.ps1') -Export
$wfTransfer | Format-List
```

Çıktıdaki `Archive` ve `ChecksumFile` dosyalarını birlikte taşı. Son bildirilen HEAD `540ac03ff6fe3a6f4d2a10cfe2124b62adc8bc23` idi. Script işlem anındaki gerçek HEAD’i alır ve stage edilmiş dosyaları, unstaged değişiklikleri, silinmiş dosyaları ve Git’in ignore etmediği untracked dosyaları kaydeder. Repo içinde bulunan Harness² uyarlaması, agent tanımları ve workflow’lar bu kapsamdadır.

Mevcutsa şu kanıt klasörleri de arşive girer.

- `TestResults/batch3-review-20261204-r2`
- `TestResults/safe-20261204-164054`
- `TestResults/safe-20261204-163803`
- `TestResults/m040a1-operator-package`

Arşiv özel kaynak kodu ve geçmişi içerir. YAVUZ’un kullanıcı profili, Git remote URL’leri, kimlik bilgisi ayarları ve makineye özgü Git hook ayarları kapsam dışıdır. Git’in ignore ettiği build ve publish çıktıları atlanır.

### Arşivi ve kurulum scriptlerini VM’ye kopyala

Hyper-V host üzerinde **yönetici PowerShell** kullan. Host ayrı bir makineyse scriptleri ve arşiv çiftini önce o hosta kopyala. Bu durumda `$wfKit` kurulum klasörünü, `$wfTransfer` ise `Archive` ve `ChecksumFile` yollarını içermeli. PowerShell Direct, çalışan VM’ye host üzerinden dosya kopyalar. [Microsoft PowerShell Direct](https://learn.microsoft.com/windows-server/virtualization/hyper-v/powershell-direct)

```powershell
$wfSession = New-PSSession -VMName 'WinForge-Dev01' -Credential (Get-Credential)
try {
    Invoke-Command -Session $wfSession -ScriptBlock {
        New-Item -ItemType Directory -Force -Path 'C:\WinForge-Setup', 'C:\WinForge-Transfer' | Out-Null
    }
    $wfScripts = @(Get-ChildItem -LiteralPath $wfKit -Filter '*.ps1' -File)
    Copy-Item -ToSession $wfSession -LiteralPath $wfScripts.FullName -Destination 'C:\WinForge-Setup'
    Copy-Item -ToSession $wfSession -LiteralPath @($wfTransfer.Archive, $wfTransfer.ChecksumFile) -Destination 'C:\WinForge-Transfer'
}
finally {
    Remove-PSSession -Session $wfSession
}
```

Başka bir hipervizör kullanıyorsan aynı scriptleri ve arşiv çiftini güvenilir dosya aktarımıyla ilgili iki klasöre yerleştir. Kurulum için gerekli dosyalar dört PowerShell scripti, ZIP ve SHA-256 dosyasıdır.

## 3. Yeni VM içinde araçları kur ve FullSafe’i çalıştır

Geliştirmede kullanacağın hesapla **64 bit Windows PowerShell** veya **PowerShell 7** aç. Kurulum sırasında Windows gerekirse UAC onayı isteyebilir.

```powershell
$wfKit = 'C:\WinForge-Setup'
Get-ChildItem -LiteralPath $wfKit -Filter '*.ps1' -File |
    ForEach-Object { Unblock-File -LiteralPath $_.FullName }
$wfArchives = @(Get-ChildItem -LiteralPath 'C:\WinForge-Transfer' -Filter 'WinForge-Workspace-*.zip' -File)
if ($wfArchives.Count -ne 1) { throw 'Kullanılacak arşivi -ArchivePath ile açıkça belirt.' }
& (Join-Path $wfKit 'Initialize-WinForgeDevTools.ps1') -ArchivePath ($wfArchives[0].FullName) -RunFullSafe
```

Script Git, PowerShell 7, Node.js LTS, Python 3.13, .NET SDK, Codex CLI, Antigravity CLI ve WinApp CLI’yi kurar veya mevcut kurulumları kullanır. .NET SDK sürümü `global.json` dosyasından okunur. Bu dosya yoksa aktarım raporundaki `10.0.303` kullanılır. Codex CLI varsayılanı `0.174.0`. Antigravity Google’ın resmî kurucusundan gelir. WinApp CLI gerekirse ayrı kurulabilir.

Repo yeni VM’de `%USERPROFILE%\source\WinForge-dev` altında açılır. Bu yerleşim, Windows sandbox’ındaki kullanıcı profili dışı yazma kısıtına takılmadan workspace’i kullanmanı sağlar. Aktarım ZIP’in ve dosyaların SHA-256 değerlerini, HEAD, ref’ler, Git durumu ve nesne bağlantılarını doğrular. `-RunFullSafe` yeni VM’de NuGet restore ve FullSafe çalıştırır. Aktarım başarılı olduysa ve sonraki adım kesildiyse, aynı komutu `-ArchivePath` parametresini kaldırarak yeniden çalıştır. [Antigravity Windows sandbox](https://antigravity.google/docs/sandbox/?tab=cli)

- **WinGet görünmüyorsa** App Installer’ı güncelle. Mevcut paket kaydını yenilemek için `Add-AppxPackage -RegisterByFamilyName -MainPackage Microsoft.DesktopAppInstaller_8wekyb3d8bbwe` çalıştırılabilir. [Microsoft WinGet kurulumu](https://learn.microsoft.com/windows/package-manager/winget/)
- **Google kurucusunun hash’i değişmişse** Antigravity CLI’yi resmî kurulum sayfasından yükle ve kurulum scriptini `-ArchivePath` olmadan yeniden çalıştır. [Antigravity CLI kurulumu](https://antigravity.google/docs/cli/tutorial/)
- **WinApp CLI gerekirse** `winget install --id Microsoft.winappcli --exact --source winget` ile tamamla. Canlı UI kabulüne geçmeden önce `winapp ui --help` ile komutun kullanılabildiğini doğrula. [WinApp CLI](https://github.com/microsoft/winappCli)
- **Script imza hatası verirse** `Get-ExecutionPolicy -List` ile geçerli politikayı gör. Paketten çıkan scriptlere uygulanan `Unblock-File`, indirilen dosya işaretini temizler. Kurumun `AllSigned` ilkesi geçerliyse imzalı script gerekir.

## 4. Agent’ları yeni VM’de aç

Normal yetkili PowerShell aç. İlk oturumu interaktif başlat ve kendi hesabınla giriş yap. Aynı checkout’ta bir agent yazarken diğerini inceleme için salt okunur başlatabilir veya sıralı kullanabilirsin.

```powershell
$wfLauncher = 'C:\WinForge-Setup\Start-WinForgeAgent.ps1'
& $wfLauncher -Agent Codex
# Codex oturumundan çıktıktan sonra
& $wfLauncher -Agent Antigravity
```

Codex başlatıcısı Sol Max, `workspace-write` ve `on-request` kullanır. Codex salt okunur inceleme komutu `& $wfLauncher -Agent Codex -Mode Review`. Antigravity başlatıcısı Neon, `accept-edits` ve terminal sandbox ile açılır. Kurulum, yeni Antigravity profilinde `proceed-in-sandbox` ve kapalı workspace dışı erişim ayarlarını oluşturur. Önceden kurulmuş profilde bu ayarları `/config` üzerinden kontrol et.

İlk oturumda repo kökünü, `docs/HANDOFF.md`, `docs/DEVELOPMENT_TRACKER.md` ve varsa `docs/WINFORGE_CODEX_HARNESS.md` dosyalarını kontrol et. Antigravity’de `/skills` ile WinForge ve Harness² skill’lerini, repo kökünden `agy agents` ile custom agent’ları gör. Codex’te repo ayarlarının yüklendiğini doğrula. Microsoft Learn veya Context7 bağlantısı önceki kullanıcı profiline aitse proje dokümanlarındaki ayarlarla yeni oturumda ekle. Harness²’nin repo içindeki uyarlaması arşivle taşınır. [Antigravity CLI komutları](https://antigravity.google/docs/cli/reference/) · [Codex Windows sandbox](https://developers.openai.com/codex/windows)

İlk FullSafe sonucu ve aktarılan önceki kanıtlar farklı koşulara aittir. G6, G7 ve G8 kabul adımları kendi takip kayıtlarında kalır. Geliştirmeye `docs/HANDOFF.md` içindeki güncel açık dilimden devam et.

