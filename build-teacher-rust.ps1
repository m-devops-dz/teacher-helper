# Builds the minimal Rust Teacher console (Windows 7 SP0+ compatible, zero .NET dependency)
# using the local toolchain in .toolchain\ on H: (never writes to C:).
#
# Usage:
#   .\build-teacher-rust.ps1                    # builds 64-bit (x86_64) release
#   .\build-teacher-rust.ps1 -Arch x86          # builds 32-bit (i686) release
#   .\build-teacher-rust.ps1 -Arch both         # builds both 64-bit and 32-bit
#   .\build-teacher-rust.ps1 -Arch x86 -Installer # builds 32-bit + Inno Setup installer in dist\
#   .\build-teacher-rust.ps1 -Test              # runs unit tests
param(
    [ValidateSet('x64', 'x86', 'both')]
    [string]$Arch = 'x64',
    [switch]$Test,
    [switch]$Installer
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$tc = Join-Path $root '.toolchain'

$env:RUSTUP_HOME = Join-Path $tc 'rustup'
$env:CARGO_HOME = Join-Path $tc 'cargo'
$env:TEMP = Join-Path $tc 'tmp'
$env:TMP = Join-Path $tc 'tmp'
$cargoBin = Join-Path $env:CARGO_HOME 'bin'
$cargo = Join-Path $cargoBin 'cargo.exe'

if (-not (Test-Path $cargo)) {
    throw "Local Rust toolchain not found at $cargo."
}

$env:PATH = "$cargoBin;$env:PATH"
if ($Arch -in 'x86', 'both') {
    $mingw32 = 'H:\msys64\mingw32\bin'
    if (Test-Path "$mingw32\gcc.exe") {
        $env:PATH = "$mingw32;$env:PATH"
        $env:CARGO_TARGET_I686_PC_WINDOWS_GNU_LINKER = "$mingw32\gcc.exe"
    }
}
$manifest = Join-Path $root 'src\TeacherHelper.Teacher.Rust\Cargo.toml'

if ($Test) {
    & $cargo test --manifest-path $manifest --target x86_64-pc-windows-gnu
    if ($LASTEXITCODE -ne 0) { throw "Tests failed" }
    return
}

$targets = switch ($Arch) {
    'x64'  { @(@{ Target = 'x86_64-pc-windows-gnu'; Out = 'publish\teacher-rust' }) }
    'x86'  { @(@{ Target = 'i686-pc-windows-gnu';   Out = 'publish\teacher-rust-x86' }) }
    'both' { @(
        @{ Target = 'x86_64-pc-windows-gnu'; Out = 'publish\teacher-rust' },
        @{ Target = 'i686-pc-windows-gnu';   Out = 'publish\teacher-rust-x86' }
    ) }
}

$objdump = 'H:\msys64\mingw64\bin\objdump.exe'

foreach ($t in $targets) {
    Write-Host "Building $($t.Target)..."
    & $cargo build --release --manifest-path $manifest --target $t.Target
    if ($LASTEXITCODE -ne 0) { throw "Build failed for $($t.Target)" }

    $exe = Join-Path $root "src\TeacherHelper.Teacher.Rust\target\$($t.Target)\release\teacher-helper-teacher.exe"
    $outDir = Join-Path $root $t.Out
    New-Item -ItemType Directory -Force $outDir | Out-Null
    Copy-Item $exe (Join-Path $outDir 'TeacherHelper.Teacher.exe') -Force

    # Copy ffmpeg.exe / ffplay.exe next to the teacher exe if present in installer\tools
    $toolsDir = if ($t.Target -like 'i686*') { Join-Path $root 'installer\tools\x86' } else { Join-Path $root 'installer\tools' }
    foreach ($tool in 'ffmpeg.exe', 'ffplay.exe') {
        $srcTool = Join-Path $toolsDir $tool
        $dstTool = Join-Path $outDir $tool
        if ((Test-Path $srcTool) -and -not (Test-Path $dstTool)) {
            Copy-Item $srcTool $dstTool -Force
        }
    }

    $sizeKb = [math]::Round((Get-Item $exe).Length / 1KB, 1)
    Write-Host "  -> $outDir\TeacherHelper.Teacher.exe ($sizeKb KB)"

    if (Test-Path $objdump) {
        $dlls = & $objdump -p $exe | Select-String 'DLL Name:' | ForEach-Object { ($_ -split 'DLL Name:\s*')[1].Trim() }
        Write-Host "  DLL imports: $($dlls -join ', ')"
        $bad = $dlls | Where-Object { $_ -match '^api-ms-win-crt|^ucrtbase|^api-ms-win-core-synch-l1-2' }
        if ($bad) {
            Write-Warning "  WARNING: Non-Win7-SP0 DLL imports detected: $($bad -join ', ')"
        }
    }
}

if ($Installer) {
    $iscc = @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $iscc) { throw 'Inno Setup 6 (ISCC.exe) not found.' }

    $version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if (-not $version) { $version = '1.3.55' }
    New-Item -ItemType Directory -Force (Join-Path $root 'dist') | Out-Null

    $instArches = if ($Arch -eq 'both') { @('x86', 'x64') } else { @($Arch) }
    foreach ($a in $instArches) {
        Write-Host "Building Inno Setup installer ($a, v$version)..."
        & $iscc /Q "/DAppVersion=$version" "/DArch=$a" (Join-Path $root 'installer\teacher-rust.iss')
        if ($LASTEXITCODE -ne 0) { throw "Installer build failed for $a" }
        $setupPath = Join-Path $root "dist\MyClassRoom-Teacher-Setup-Win7SP0-$a.exe"
        $mb = [math]::Round((Get-Item $setupPath).Length / 1MB, 1)
        Write-Host "  -> $setupPath ($mb MB)"
    }
}
