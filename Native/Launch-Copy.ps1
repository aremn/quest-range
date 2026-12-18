# Local stereo test only. Never launch the Steam installation.
[CmdletBinding()]
param([string]$CopyRoot = (Join-Path $PSScriptRoot '..\out\dota-copy\dota'))

$ErrorActionPreference = 'Stop'
$copy = (Resolve-Path -LiteralPath $CopyRoot).Path
if ($copy -match 'steamapps' -or !(Test-Path -LiteralPath "$copy\.qr_isolated_copy")) {
    throw "Expected an isolated copy: $copy"
}
if (Get-Process dota2, Quest -ErrorAction SilentlyContinue) { throw 'Dota or Quest already running' }
$bin = Join-Path $copy 'game\bin\win64'
$arguments = @('-tools', '-addon', 'quest_range', '-insecure', '-dx11', '-novid', '-condebug',
    '-windowed', '-w', '1664', '-h', '1664', '+engine_no_focus_sleep', '0', '+fog_enable', '0',
    '+dota_launch_custom_game', 'quest_range', 'dota')
Start-Process -FilePath "$bin\dota2.exe" -WorkingDirectory $bin -ArgumentList $arguments -PassThru
