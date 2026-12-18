# Deploys or removes the Stage 1 observation proxy DLL (version.dll) strictly inside out/dota-copy/dota.
[CmdletBinding()]
param(
    [switch]$Remove,
    [string]$CopyRoot = (Join-Path $PSScriptRoot '..\out\dota-copy\dota'),
    [string]$BuildDll = (Join-Path $PSScriptRoot '..\out\native-build\Release\version.dll')
)
$ErrorActionPreference = 'Stop'
$resolvedCopy = [System.IO.Path]::GetFullPath($CopyRoot)
if ($resolvedCopy -match '(?i)steamapps') {
    throw "Refusing to touch steamapps: $resolvedCopy"
}
$target = Join-Path $resolvedCopy 'game\bin\win64\version.dll'
$marker = Join-Path $resolvedCopy '.qr_isolated_copy'

if ($Remove) {
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Force
        Write-Host "Removed $target"
    } else {
        Write-Host "Already clean: $target not present"
    }
    return
}

if (-not (Test-Path -LiteralPath (Join-Path $resolvedCopy 'game\bin\win64\dota2.exe'))) {
    throw "Isolated copy not found at $resolvedCopy"
}
if (-not (Test-Path -LiteralPath $BuildDll)) {
    throw "Built DLL not found at $BuildDll. Build Native/ first."
}
if (-not (Test-Path -LiteralPath $marker)) {
    Set-Content -LiteralPath $marker -Value "Quest Range isolated copy marker (outside steamapps)" -Encoding UTF8
}
Copy-Item -LiteralPath $BuildDll -Destination $target -Force
Write-Host "Deployed proxy DLL -> $target"
