# FFmpeg'i (BtbN GPL derlemesi: x264, x265, SVT-AV1, libvpx, zimg, libvmaf, NVENC/QSV/AMF) indirip
# uygulamanın yanındaki ffmpeg\bin klasörüne koyar. Kullanım:
#   powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1 [-Target <klasör>]
param(
    [string]$Target = (Join-Path $PSScriptRoot "..\src\FFmpegBatchGui.App\bin\Debug\net10.0-windows\ffmpeg")
)
$ErrorActionPreference = "Stop"
$url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip"
$zip = Join-Path $env:TEMP "ffmpeg-btbn.zip"
$tmp = Join-Path $env:TEMP "ffmpeg-btbn"

Write-Host "İndiriliyor: $url"
Invoke-WebRequest -Uri $url -OutFile $zip
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
Expand-Archive -Path $zip -DestinationPath $tmp
$bin = Get-ChildItem $tmp -Recurse -Filter ffmpeg.exe | Select-Object -First 1
New-Item -ItemType Directory -Force -Path (Join-Path $Target "bin") | Out-Null
Copy-Item (Join-Path $bin.DirectoryName "*.exe") (Join-Path $Target "bin") -Force
Remove-Item $zip -Force
Remove-Item $tmp -Recurse -Force
Write-Host "Hazır: $(Join-Path $Target 'bin')"
& (Join-Path $Target "bin\ffmpeg.exe") -hide_banner -version | Select-Object -First 1
