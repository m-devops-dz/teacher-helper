# Builds both programs (.NET Framework 4.5) and, if Inno Setup 6 is installed, the two installers.
#   .\build.ps1               -> publish\ + dist\
#   .\build.ps1 -NoInstaller  -> publish\ only
# dist\ is what goes on the USB stick: both setups (+ the .NET installer, only needed for Windows 7).
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

foreach ($name in 'Student', 'Teacher') {
    dotnet build "src\TeacherHelper.$name\TeacherHelper.$name.csproj" -c Release -nologo -v q -p:DebugType=none `
        -o "publish\$($name.ToLower())"
    if ($LASTEXITCODE -ne 0) { throw "Building $name failed" }
}

if ($NoInstaller) { return }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning 'Inno Setup 6 not found (winget install JRSoftware.InnoSetup); installers were not built.'
    return
}
foreach ($tool in 'ffmpeg.exe', 'ffplay.exe', 'ndp48-x86-x64-allos-enu.exe') {
    if (-not (Test-Path "installer\tools\$tool")) {
        throw "installer\tools\$tool missing: run installer\tools\download.ps1 first."
    }
}
# 32-bit Windows gets its own ffmpeg/ffplay: installer\tools\build-ffmpeg.sh from an MSYS2 MINGW32 shell
foreach ($tool in 'ffmpeg.exe', 'ffplay.exe') {
    if (-not (Test-Path "installer\tools\x86\$tool")) {
        throw "installer\tools\x86\$tool missing: run installer\tools\build-ffmpeg.sh from an MSYS2 MINGW32 shell first."
    }
}
# One version for both programs and both setups: <Version> in Directory.Build.props (raise it for every new feature).
$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No <Version> in Directory.Build.props' }
New-Item -ItemType Directory -Force dist | Out-Null
& $iscc /Q "/DAppVersion=$version" installer\student.iss
if ($LASTEXITCODE -ne 0) { throw 'Student installer failed' }
& $iscc /Q "/DAppVersion=$version" installer\teacher.iss
if ($LASTEXITCODE -ne 0) { throw 'Teacher installer failed' }
Copy-Item installer\tools\ndp48-x86-x64-allos-enu.exe dist\ -Force
Get-ChildItem dist\*.exe | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
