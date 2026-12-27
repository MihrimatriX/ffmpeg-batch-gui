# Yayınlanmış uygulamadan dağıtım dosyalarını üretir: kurulum paketi (Inno Setup), taşınabilir zip ve
# SHA-256 listesi. Önce uygulama yayınlanmış olmalıdır:
#   dotnet publish src/FFmpegBatchGui.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
# Kullanım:
#   pwsh tools\build-installer.ps1 [-Version 1.2.3] [-PublishDir publish] [-OutDir dist]
# Sürüm verilmezse Directory.Build.props içindeki <Version> kullanılır. Inno Setup 6 kurulu değilse ve
# Chocolatey varsa kurulur (derleme makinesi için); yoksa nereden indirileceği söylenir.
param(
    [string]$Version = "",
    [string]$PublishDir = "publish",
    [string]$OutDir = "dist"
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot

if (-not $Version) {
    $props = Get-Content -Raw -LiteralPath (Join-Path $root "Directory.Build.props")
    if ($props -notmatch '<Version>([^<]+)</Version>') { throw "Directory.Build.props içinde <Version> bulunamadı." }
    $Version = $Matches[1].Trim()
}
if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$') { throw "Sürüm 1.2.3 ya da 1.2.3-beta.1 biçiminde olmalı: '$Version'" }
# Dosya özelliklerindeki sürüm yalnızca sayı alır: "1.2.3-beta.1" -> "1.2.3.0"
$numeric = ($Version -split '-')[0] + ".0"

$publish = (Resolve-Path -LiteralPath $PublishDir).Path
$exe = Join-Path $publish "FFmpegBatchGui.exe"
if (-not (Test-Path -LiteralPath $exe)) { throw "Yayınlanmış uygulama bulunamadı: $exe" }
# Kurulum paketi de zip de bu klasörden üretilir; lisans metni olmadan dağıtım yapılmasın.
$license = Join-Path $publish "LICENSE.txt"
if (-not (Test-Path -LiteralPath $license)) { throw "Lisans metni yayın klasöründe yok: $license" }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$out = (Resolve-Path -LiteralPath $OutDir).Path

function Find-Iscc {
    $command = Get-Command iscc -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }
    foreach ($folder in @(${env:ProgramFiles(x86)}, $env:ProgramFiles)) {
        if (-not $folder) { continue }
        $candidate = Join-Path $folder "Inno Setup 6\ISCC.exe"
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

$iscc = Find-Iscc
if (-not $iscc -and (Get-Command choco -ErrorAction SilentlyContinue)) {
    Write-Host "Inno Setup bulunamadı; Chocolatey ile kuruluyor..."
    choco install innosetup -y --no-progress
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup kurulamadı (choco $LASTEXITCODE)." }
    $iscc = Find-Iscc
}
if (-not $iscc) { throw "Inno Setup 6 (ISCC.exe) bulunamadı. https://jrsoftware.org/isinfo.php adresinden kurabilirsiniz." }

Write-Host "Kurulum paketi derleniyor: sürüm $Version ($iscc)"
& $iscc "/Qp" "/DAppVersion=$Version" "/DNumericVersion=$numeric" "/DPublishDir=$publish" "/DOutputDir=$out" (Join-Path $root "installer\FFmpegBatchGui.iss")
if ($LASTEXITCODE -ne 0) { throw "Inno Setup derlemesi $LASTEXITCODE koduyla bitti." }
$setup = Join-Path $out "FFmpegBatchGui-$Version-win-x64-setup.exe"
if (-not (Test-Path -LiteralPath $setup)) { throw "Kurulum paketi oluşmadı: $setup" }

# Kurulum istemeyenler için: uygulama klasörü, zip içinde. Zip açılınca "FFmpeg Batch GUI" klasörü çıkar; uygulama
# ayarlarını, kuyruğunu ve indirdiği FFmpeg'i o klasörün içinde tutar, başka hiçbir yere yazmaz.
# (Yerel kitaplıklar exe'nin içine gömülmez: gömülselerdi her açılışta %TEMP% altına çıkarılırlardı.)
$zip = Join-Path $out "FFmpegBatchGui-$Version-win-x64-portable.zip"
$stage = Join-Path $out "_zip"
$folder = Join-Path $stage "FFmpeg Batch GUI"
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
New-Item -ItemType Directory -Path $folder | Out-Null
Get-ChildItem -LiteralPath $publish -Exclude *.pdb | Copy-Item -Destination $folder -Recurse
Compress-Archive -LiteralPath $folder -DestinationPath $zip -Force
Remove-Item -LiteralPath $stage -Recurse -Force

# İndirenler dosyayı doğrulayabilsin
$sums = Join-Path $out "SHA256SUMS.txt"
$lines = foreach ($file in @($setup, $zip)) {
    "{0}  {1}" -f (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant(), (Split-Path -Leaf $file)
}
# BOM'suz ve LF ile: "sha256sum -c" de okuyabilsin
[System.IO.File]::WriteAllText($sums, (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))

Get-ChildItem -LiteralPath $out -File | ForEach-Object { Write-Host ("  {0,-55} {1,8:N1} MB" -f $_.Name, ($_.Length / 1MB)) }
