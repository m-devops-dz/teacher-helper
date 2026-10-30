# Builds both programs as single self-contained .exe files and, if Inno Setup 6 is installed, the two installers.
#   .\build.ps1               -> publish\ + dist\
#   .\build.ps1 -NoInstaller  -> publish\ only
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

foreach ($name in 'Student', 'Teacher') {
    dotnet publish "src\TeacherHelper.$name\TeacherHelper.$name.csproj" -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
        -p:DebugType=none -o "publish\$($name.ToLower())"
    if ($LASTEXITCODE -ne 0) { throw "Publishing $name failed" }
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
foreach ($tool in 'MoonlightSetup.exe', 'VC_redist.x64.exe', 'SunshineSetup.msi') {
    if (-not (Test-Path "installer\tools\$tool")) {
        Write-Warning "installer\tools\$tool missing: run installer\tools\download.ps1 to bundle it."
    }
}
& $iscc /Q installer\student.iss
& $iscc /Q installer\teacher.iss
Get-ChildItem dist\*.exe | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
