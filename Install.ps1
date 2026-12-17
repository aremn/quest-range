[CmdletBinding()]
param([string] $Dota)
$ErrorActionPreference = 'Stop'
$client = Join-Path $PSScriptRoot 'out\Quest.exe'
if (!(Test-Path -LiteralPath $client)) { throw 'Run dotnet publish Quest -c Release -o out first.' }
$options = @('--install')
if ($Dota) { $options += $Dota }
& $client @options
if ($LASTEXITCODE -ne 0) { throw 'Quest Range --install failed.' }
