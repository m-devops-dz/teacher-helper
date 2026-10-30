# Downloads the latest official Moonlight (student) and Sunshine (teacher) Windows installers from GitHub
# so the setup programs can install them silently. Run once before build.ps1 (needs Internet).
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-LatestAsset([string]$repo, [string]$pattern, [string]$target) {
    $release = Invoke-RestMethod "https://api.github.com/repos/$repo/releases/latest" -Headers @{ 'User-Agent' = 'TeacherHelper' }
    $asset = $release.assets | Where-Object { $_.name -match $pattern } | Select-Object -First 1
    if (-not $asset) { throw "No asset matching '$pattern' in $repo $($release.tag_name)" }
    Write-Host "$repo $($release.tag_name): $($asset.name) -> $target"
    Invoke-WebRequest $asset.browser_download_url -OutFile (Join-Path $PSScriptRoot $target) -UseBasicParsing
}

Get-LatestAsset 'moonlight-stream/moonlight-qt' '^MoonlightSetup-.*\.exe$' 'MoonlightSetup.exe'
Get-LatestAsset 'LizardByte/Sunshine' '^Sunshine-Windows-AMD64-installer\.msi$' 'SunshineSetup.msi'

# Moonlight's setup otherwise downloads the Visual C++ runtime during installation (fails without Internet).
Write-Host 'Microsoft Visual C++ runtime -> VC_redist.x64.exe'
Invoke-WebRequest 'https://aka.ms/vc14/vc_redist.x64.exe' -OutFile (Join-Path $PSScriptRoot 'VC_redist.x64.exe') -UseBasicParsing
