# Kurulum paketini gerçekten dener: sessizce kurar, dosyaların, Başlat menüsü kısayolunun ve sağ tık
# menüsünün yerinde olduğuna bakar, sonra kaldırır ve geride bir şey kalmadığını doğrular.
# Derleme makinesinde çalıştırılmak içindir: kendi bilgisayarınızda çalıştırırsanız kurulu kopyayı kaldırır.
# Kullanım:
#   pwsh tools\test-installer.ps1 -Installer dist\FFmpegBatchGui-1.2.3-win-x64-setup.exe
param(
    [Parameter(Mandatory = $true)][string]$Installer
)
$ErrorActionPreference = "Stop"

function Invoke-Checked([string]$File, [string[]]$Arguments, [string]$What) {
    $process = Start-Process -FilePath $File -ArgumentList $Arguments -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "$What $($process.ExitCode) koduyla bitti." }
}

function Get-MenuCommand([string]$Where) {
    $key = Get-Item -LiteralPath "HKCU:\Software\Classes\$Where\shell\FFmpegBatchGui\command" -ErrorAction SilentlyContinue
    if ($key) { return $key.GetValue("") }
    return $null
}

function Get-MenuLabel([string]$Where) {
    $key = Get-Item -LiteralPath "HKCU:\Software\Classes\$Where\shell\FFmpegBatchGui" -ErrorAction SilentlyContinue
    if ($key) { return $key.GetValue("") }
    return $null
}

$setup = (Resolve-Path -LiteralPath $Installer).Path
$dir = Join-Path ($env:SystemDrive + "\") "FFmpeg Batch GUI"
# Uygulama yalnızca kendi klasörüne yazar; eski sürümlerin kullandığı bu iki klasör hiç oluşmamalıdır.
$legacy = @((Join-Path $env:APPDATA "FFmpegBatchGui"), (Join-Path $env:LOCALAPPDATA "FFmpegBatchGui"))
$legacyBefore = $legacy | Where-Object { Test-Path -LiteralPath $_ }
$exe = Join-Path $dir "FFmpegBatchGui.exe"
$shortcut = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\FFmpeg Batch GUI.lnk"
$log = Join-Path ([System.IO.Path]::GetTempPath()) "ffbg-kurulum.log"

Write-Host "Kuruluyor: $setup"
try {
    Invoke-Checked $setup @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/TASKS=explorermenu,startmenuicon", "/LOG=`"$log`"") "Kurulum"
}
catch {
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log -Tail 60 | Write-Host }
    throw
}

if (-not (Test-Path -LiteralPath $exe)) { throw "Program kurulmadı: $exe" }
if (-not (Test-Path -LiteralPath (Join-Path $dir "LICENSE.txt"))) { throw "Lisans metni kurulmadı: $dir\LICENSE.txt" }
if (-not (Test-Path -LiteralPath $shortcut)) { throw "Başlat menüsü kısayolu yok: $shortcut" }
if (Get-ChildItem -LiteralPath $dir -Filter *.pdb -Recurse) { throw "Hata ayıklama dosyaları (.pdb) pakete girmiş." }

# Sağ tık menüsünü kurulum değil uygulamanın kendisi yazar ("--explorer-menu on"); kurulu kopyayı göstermeli
$expected = "`"$exe`" `"%1`""
# Satırın yazısı arayüz dilindedir; ayar dosyası olmayan bir makinede bu, Windows'un dilidir. Türkçe olmayan bir
# makinede İngilizce çıkması, çevirilerin (en\FFmpegBatchGui.Core.resources.dll) pakete girdiğini de gösterir.
$expectedLabel = if ((Get-UICulture).TwoLetterISOLanguageName -eq "tr") { "FFmpeg Batch GUI ile dönüştür" } else { "Convert with FFmpeg Batch GUI" }
foreach ($where in @("SystemFileAssociations\.mkv", "SystemFileAssociations\.mp3", "Directory")) {
    $command = Get-MenuCommand $where
    if ($command -ne $expected) { throw "Sağ tık menüsü ($where): beklenen '$expected', bulunan '$command'" }
    $label = Get-MenuLabel $where
    if ($label -ne $expectedLabel) { throw "Sağ tık menüsünün yazısı ($where): beklenen '$expectedLabel', bulunan '$label'" }
}
# Kurulum, uygulamayı sağ tık menüsünü yazsın diye bir kez çalıştırdı; o çalışma %AppData% altına bir şey bırakmamalı.
foreach ($folder in $legacy) {
    if ((Test-Path -LiteralPath $folder) -and ($legacyBefore -notcontains $folder)) { throw "Uygulama kendi klasörünün dışına yazdı: $folder" }
}
Write-Host "Kurulum tamam: program, kısayol ve sağ tık menüsü ('$expectedLabel') yerinde; %AppData% altında klasör oluşmadı."

$uninstaller = Join-Path $dir "unins000.exe"
if (-not (Test-Path -LiteralPath $uninstaller)) { throw "Kaldırma programı yok: $uninstaller" }
Write-Host "Kaldırılıyor..."
Invoke-Checked $uninstaller @("/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART") "Kaldırma"

# Kaldırma programı kendini geçici klasöre kopyalayıp oradan çalışır; dosyaların silinmesi birkaç saniye sürebilir
$deadline = (Get-Date).AddSeconds(30)
while ((Test-Path -LiteralPath $exe) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500 }

if (Test-Path -LiteralPath $exe) { throw "Kaldırmadan sonra program duruyor: $exe" }
if (Test-Path -LiteralPath $dir) { throw "Kaldırmadan sonra program klasörü duruyor: $dir ($((Get-ChildItem -LiteralPath $dir -Force | Select-Object -First 5 -ExpandProperty Name) -join ', '))" }
if (Test-Path -LiteralPath $shortcut) { throw "Kaldırmadan sonra kısayol duruyor: $shortcut" }
foreach ($where in @("SystemFileAssociations\.mkv", "SystemFileAssociations\.mp3", "Directory")) {
    if (Get-MenuCommand $where) { throw "Kaldırmadan sonra sağ tık menüsü duruyor: $where" }
}
Write-Host "Kaldırma tamam: geride program, kısayol ya da sağ tık menüsü kalmadı."
