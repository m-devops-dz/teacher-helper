# Builds both programs (.NET Framework 4.5) and, if Inno Setup 6 is installed, the two installers.
#   .\build.ps1               -> publish\ + dist\
#   .\build.ps1 -NoInstaller  -> publish\ only
#   .\build.ps1 -NoBump       -> same version as the last build
#   .\build.ps1 -ClassPassword x -> class password (not a zip password) written into the package's class.json files (default 999)
# Every build first raises the last number of <Version> in Directory.Build.props: a student PC refuses an update
# with the version it already has.
# dist\ is what goes on the USB stick: both setups, and for Windows 7 PCs without .NET 4.5+ the "-Win7" setups
# with the .NET installer next to them.
param([switch]$NoInstaller, [switch]$NoBump, [string]$ClassPassword = '999')
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

if (-not $NoBump) {
    $props = [IO.File]::ReadAllText("$PSScriptRoot\Directory.Build.props")
    $m = [regex]::Match($props, '<Version>(\d+)\.(\d+)\.(\d+)</Version>')
    if (-not $m.Success) { throw 'No <Version>x.y.z</Version> in Directory.Build.props' }
    $next = "$($m.Groups[1].Value).$($m.Groups[2].Value).$([int]$m.Groups[3].Value + 1)"
    [IO.File]::WriteAllText("$PSScriptRoot\Directory.Build.props", $props.Remove($m.Index, $m.Length).Insert($m.Index, "<Version>$next</Version>"))
    Write-Host "Version $next"
}

# Experimental RDP share: interop types for the Windows Desktop Sharing API, made from this PC's rdpencom.dll.
& "$PSScriptRoot\tools\rdp-interop\make-interop.ps1"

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
# Deep Freeze control (one 32-bit exe for both): tools\dfctl\build.sh from an MSYS2 MINGW32 shell
if (-not (Test-Path "installer\tools\dfctl.exe")) {
    throw "installer\tools\dfctl.exe missing: run tools\dfctl\build.sh from an MSYS2 MINGW32 shell first."
}
# "تجميد قاعتي" (sent to the student PCs from the teacher app): H:\ai-projects\freez, tools\build-dist.ps1 builds
# FreezSetup.exe; copy it here. Taken from there when it is newer.
$freezSetup = 'H:\ai-projects\freez\FreezSetup.exe'
if ((Test-Path $freezSetup) -and (-not (Test-Path 'installer\tools\FreezSetup.exe') -or
        (Get-Item $freezSetup).LastWriteTime -gt (Get-Item 'installer\tools\FreezSetup.exe').LastWriteTime)) {
    Copy-Item $freezSetup 'installer\tools\FreezSetup.exe' -Force
}
if (-not (Test-Path 'installer\tools\FreezSetup.exe')) {
    throw "installer\tools\FreezSetup.exe missing: build it with tools\build-dist.ps1 in the freez project and copy it here."
}
# One version for both programs and both setups: <Version> in Directory.Build.props (raise it for every new feature).
$version = ([xml](Get-Content Directory.Build.props)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
if (-not $version) { throw 'No <Version> in Directory.Build.props' }
New-Item -ItemType Directory -Force dist | Out-Null
# Normal setups (Windows 8 → 11, and updates sent from the teacher), then the "-Win7" ones that also install .NET.
foreach ($variant in @(), @('/DWin7')) {
    & $iscc /Q "/DAppVersion=$version" @variant installer\student.iss
    if ($LASTEXITCODE -ne 0) { throw "Student installer failed $variant" }
    & $iscc /Q "/DAppVersion=$version" @variant installer\teacher.iss
    if ($LASTEXITCODE -ne 0) { throw "Teacher installer failed $variant" }
}
Copy-Item installer\tools\ndp48-x86-x64-allos-enu.exe dist\ -Force
Get-ChildItem dist\*.exe | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }

# Ready-to-copy package: dist\MyClassRoom-<version>-<date>.zip with both setups, and windows7\ holding the "-Win7"
# setups + the .NET installer. Each folder gets class.json with the class password, so no setup asks anything.
$zipPath = "$PSScriptRoot\dist\MyClassRoom-$version-$(Get-Date -Format 'yyyy-MM-dd').zip"
$classJson = [Text.Encoding]::UTF8.GetBytes("{ `"ClassPassword`": `"$ClassPassword`" }`r`n")
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
$zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
try {
    $entries = [ordered]@{
        'MyClassRoom-Teacher-Setup.exe'               = 'dist\MyClassRoom-Teacher-Setup.exe'
        'MyClassRoom-Student-Setup.exe'               = 'dist\MyClassRoom-Student-Setup.exe'
        'windows7/MyClassRoom-Teacher-Setup-Win7.exe' = 'dist\MyClassRoom-Teacher-Setup-Win7.exe'
        'windows7/MyClassRoom-Student-Setup-Win7.exe' = 'dist\MyClassRoom-Student-Setup-Win7.exe'
        'windows7/ndp48-x86-x64-allos-enu.exe'        = 'installer\tools\ndp48-x86-x64-allos-enu.exe'
    }
    foreach ($e in $entries.GetEnumerator()) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, "$PSScriptRoot\$($e.Value)", $e.Key, 'Optimal')
    }
    foreach ($name in 'class.json', 'windows7/class.json') {
        $s = $zip.CreateEntry($name).Open()
        try { $s.Write($classJson, 0, $classJson.Length) } finally { $s.Dispose() }
    }
}
finally { $zip.Dispose() }
Write-Host "Package: $zipPath ($([math]::Round((Get-Item $zipPath).Length / 1MB, 1)) MB, class password $ClassPassword)"
