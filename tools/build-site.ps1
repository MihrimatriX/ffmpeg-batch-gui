# Tanıtım sitesini (GitHub Pages) üretir: site\ içindeki Türkçe (index.html) ve İngilizce (en.html) şablonların sürüm,
# tarih ve indirme adreslerini doldurur,
# ekran görüntülerini ve simgeyi yanına koyar. Görüntüler testlerin o an ürettikleridir; site arayüzün gerisinde kalmaz.
# Kullanım:
#   $env:FFMPEG_BATCH_GUI_SCREENSHOT_DIR = "$pwd\screenshots"; dotnet test
#   pwsh tools\build-site.ps1 -Version 1.2.3 [-DistDir dist] [-ScreenshotDir screenshots] [-OutDir _site]
# dist klasörünü tools\build-installer.ps1 üretir; dosya boyutları oradan okunur.
param(
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$DistDir = "dist",
    [string]$ScreenshotDir = "screenshots",
    [string]$OutDir = "_site",
    [string]$Repository = $(if ($env:GITHUB_REPOSITORY) { $env:GITHUB_REPOSITORY } else { "MihrimatriX/ffmpeg-batch-gui" })
)
$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$turkish = [System.Globalization.CultureInfo]::GetCultureInfo("tr-TR")

function Get-Megabytes([string]$Name) {
    $path = Join-Path $DistDir $Name
    if (-not (Test-Path -LiteralPath $path)) { throw "Dağıtım dosyası yok: $path (önce tools\build-installer.ps1 -Version $Version)" }
    return [math]::Round((Get-Item -LiteralPath $path).Length / 1MB).ToString($turkish)
}

$setup = "FFmpegBatchGui-$Version-win-x64-setup.exe"
$zip = "FFmpegBatchGui-$Version-win-x64-portable.zip"
$owner, $name = $Repository -split '/'
$repo = "https://github.com/$Repository"
$download = "$repo/releases/download/v$Version"

$values = @{
    SURUM          = $Version
    TARIH          = (Get-Date).ToString("d MMMM yyyy", $turkish)
    TARIH_EN       = (Get-Date).ToString("MMMM d, yyyy", [System.Globalization.CultureInfo]::GetCultureInfo("en-US"))
    DEPO           = $repo
    SITE           = "https://$($owner.ToLowerInvariant()).github.io/$name/"
    SURUM_ADRESI   = "$repo/releases/tag/v$Version"
    KURULUM_ADRESI = "$download/$setup"
    KURULUM_MB     = Get-Megabytes $setup
    ZIP_ADRESI     = "$download/$zip"
    ZIP_MB         = Get-Megabytes $zip
    SHA_ADRESI     = "$download/SHA256SUMS.txt"
}

$pages = @{}
foreach ($page in @("index.html", "en.html")) {
    $html = [System.IO.File]::ReadAllText((Join-Path $root "site\$page"))
    foreach ($key in $values.Keys) { $html = $html.Replace("{{$key}}", $values[$key]) }
    if ($html -match '\{\{.*?\}\}') { throw "$page şablonunda karşılığı olmayan yer kaldı: $($Matches[0])" }
    $pages[$page] = $html
}

if (Test-Path -LiteralPath $OutDir) { Remove-Item -LiteralPath $OutDir -Recurse -Force }
$shots = Join-Path $OutDir "ekran"
New-Item -ItemType Directory -Force -Path $shots | Out-Null
$out = (Resolve-Path -LiteralPath $OutDir).Path

# Yalnızca sayfanın gerçekten kullandığı görüntüler kopyalanır; eksik biri varsa site kırık resimle yayımlanmasın.
$used = [regex]::Matches(($pages.Values -join "`n"), '(?:src|srcset)="ekran/([^"]+)"') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
foreach ($file in $used) {
    $source = Join-Path $ScreenshotDir $file
    if (-not (Test-Path -LiteralPath $source)) { throw "Ekran görüntüsü yok: $source (testler FFMPEG_BATCH_GUI_SCREENSHOT_DIR ile çalıştırılmalı)" }
    Copy-Item -LiteralPath $source -Destination $shots
}
Copy-Item -LiteralPath (Join-Path $root "src\FFmpegBatchGui.App\Assets\app.ico") -Destination $out
Copy-Item -LiteralPath (Join-Path $root "site\site.css") -Destination $out
foreach ($page in $pages.Keys) {
    [System.IO.File]::WriteAllText((Join-Path $out $page), $pages[$page], (New-Object System.Text.UTF8Encoding($false)))
}

Write-Host "Site hazır: $out (sürüm $Version, $($used.Count) ekran görüntüsü)"
