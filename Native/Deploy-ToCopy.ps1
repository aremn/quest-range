# Deploys or removes the stereo proxy DLL (amd_ags_x64.dll -> amd_ags_x64_orig.dll) strictly inside out/dota-copy/dota.
# Also installs the addon of this build into the copy: Quest.exe, Lua and Panorama must speak the same protocol.
[CmdletBinding()]
param(
    [switch]$Remove,
    [string]$CopyRoot = (Join-Path $PSScriptRoot '..\out\dota-copy\dota'),
    [string]$BuildDll = (Join-Path $PSScriptRoot '..\out\native-build\Release\amd_ags_x64.dll'),
    # Built by Pack.ps1.
    [string]$Client = (Join-Path $PSScriptRoot '..\out\single\Quest.exe')
)
$ErrorActionPreference = 'Stop'
$resolvedCopy = [System.IO.Path]::GetFullPath($CopyRoot)
if ($resolvedCopy -match '(?i)steamapps') {
    throw "Refusing to touch steamapps: $resolvedCopy"
}
$binDir = Join-Path $resolvedCopy 'game\bin\win64'
$target = Join-Path $binDir 'amd_ags_x64.dll'
$orig = Join-Path $binDir 'amd_ags_x64_orig.dll'
$oldVersion = Join-Path $binDir 'version.dll'
$marker = Join-Path $resolvedCopy '.qr_isolated_copy'

if (Test-Path -LiteralPath $oldVersion) {
    Remove-Item -LiteralPath $oldVersion -Force
}

if ($Remove) {
    if (Test-Path -LiteralPath $orig) {
        Move-Item -LiteralPath $orig -Destination $target -Force
        Write-Host "Restored original $target"
    } else {
        Write-Host "Already clean: $orig not present"
    }
    return
}

if (-not (Test-Path -LiteralPath (Join-Path $binDir 'dota2.exe'))) {
    throw "Isolated copy not found at $resolvedCopy"
}
if (-not (Test-Path -LiteralPath $BuildDll)) {
    throw "Built DLL not found at $BuildDll. Build Native/ first."
}
if (-not (Test-Path -LiteralPath $marker)) {
    Set-Content -LiteralPath $marker -Value "Quest Range isolated copy marker (outside steamapps)" -Encoding UTF8
}
if (-not (Test-Path -LiteralPath $orig)) {
    if (-not (Test-Path -LiteralPath $target)) {
        throw "Original amd_ags_x64.dll missing in copy: $target"
    }
    Copy-Item -LiteralPath $target -Destination $orig -Force
}
Copy-Item -LiteralPath $BuildDll -Destination $target -Force
Write-Host "Deployed proxy DLL -> $target (original backed up at amd_ags_x64_orig.dll)"

& $Client --install $resolvedCopy
if ($LASTEXITCODE -ne 0) { throw 'Could not install the addon into the copy.' }
