# Downloads the third-party files bundled with the installers (run once before build.ps1; needs Internet).
#   ffmpeg.exe / ffplay.exe  - gyan.dev "essentials" build (64-bit, runs on Windows 7 and newer; tested 9.0.2).
#                              build-ffmpeg.sh then replaces them with the minimal build (~100 MB -> ~10 MB each).
#   ndp48-x86-x64-allos-enu.exe - offline .NET Framework 4.8, only needed by Windows 7 PCs without .NET 4.5+
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$work = Join-Path $env:TEMP "teacher-helper-download"
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
New-Item -ItemType Directory $work | Out-Null

Write-Host 'FFmpeg essentials (gyan.dev)...'
Invoke-WebRequest 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip' -OutFile "$work\ffmpeg.zip" -UseBasicParsing
Expand-Archive "$work\ffmpeg.zip" "$work\ffmpeg" -Force
foreach ($exe in 'ffmpeg.exe', 'ffplay.exe') {
    $file = Get-ChildItem "$work\ffmpeg" -Recurse -Filter $exe | Select-Object -First 1
    Copy-Item $file.FullName (Join-Path $PSScriptRoot $exe) -Force
}
& (Join-Path $PSScriptRoot 'ffmpeg.exe') -hide_banner -version | Select-Object -First 1

Write-Host '.NET Framework 4.8 offline installer...'
Invoke-WebRequest 'https://go.microsoft.com/fwlink/?linkid=2088631' -OutFile (Join-Path $PSScriptRoot 'ndp48-x86-x64-allos-enu.exe') -UseBasicParsing

Remove-Item -Recurse -Force $work
