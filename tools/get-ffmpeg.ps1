# FFmpeg'i (BtbN GPL derlemesi: x264, x265, SVT-AV1, libvpx, zimg, libvmaf, NVENC/QSV/AMF) indirip
# uygulamanın yanındaki ffmpeg\bin klasörüne koyar. Uygulamadaki "FFmpeg'i indir" düğmesi de aynı dosyayı indirir;
# derleme makinesi testleri bununla koşar (build.yml). Kullanım:
#   powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1 [-Target <klasör>]
param(
    [string]$Target = (Join-Path $PSScriptRoot "..\src\FFmpegBatchGui.App\bin\Debug\net10.0-windows\ffmpeg")
)
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"   # ilerleme çubuğu Windows PowerShell'de indirmeyi kat kat yavaşlatır
$base = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest"
$name = "ffmpeg-master-latest-win64-gpl.zip"
$tmp = Join-Path ([System.IO.Path]::GetTempPath()) ("ffmpeg-btbn-" + [guid]::NewGuid().ToString("N").Substring(0, 8))
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
    $zip = Join-Path $tmp $name
    $sums = Join-Path $tmp "checksums.sha256"
    Write-Host "İndiriliyor: $base/$name"
    Invoke-WebRequest -Uri "$base/checksums.sha256" -OutFile $sums -UseBasicParsing
    Invoke-WebRequest -Uri "$base/$name" -OutFile $zip -UseBasicParsing

    $line = Get-Content -LiteralPath $sums | Where-Object { $_ -match ('^[0-9a-f]{64}\s+\*?' + [regex]::Escape($name) + '$') } | Select-Object -First 1
    if (-not $line) { throw "Yayımlanan listede $name yok: $base/checksums.sha256" }
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $line.Substring(0, 64)) {
        throw "İnen dosya yayımlanan sağlama toplamıyla uyuşmuyor. BtbN o sırada yeni derleme yüklüyor olabilir; biraz sonra yeniden deneyin."
    }

    Expand-Archive -LiteralPath $zip -DestinationPath $tmp
    $exe = Get-ChildItem -LiteralPath $tmp -Recurse -Filter ffmpeg.exe | Select-Object -First 1
    $bin = Join-Path $Target "bin"
    New-Item -ItemType Directory -Force -Path $bin | Out-Null
    Copy-Item -Path (Join-Path $exe.DirectoryName "*.exe") -Destination $bin -Force
}
finally {
    Remove-Item -LiteralPath $tmp -Recurse -Force
}
$version = & (Join-Path $bin "ffmpeg.exe") -hide_banner -version
if ($LASTEXITCODE -ne 0) { throw "İndirilen ffmpeg çalışmadı ($LASTEXITCODE)." }
Write-Host "Hazır: $bin"
Write-Host $version[0]
