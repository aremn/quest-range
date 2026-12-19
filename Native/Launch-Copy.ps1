# Local stereo test only. Never launch the Steam installation.
[CmdletBinding()]
param(
    [string]$CopyRoot = (Join-Path $PSScriptRoot '..\out\dota-copy\dota'),
    [string]$Client
)

$ErrorActionPreference = 'Stop'
$copy = (Resolve-Path -LiteralPath $CopyRoot).Path
if ($copy -match 'steamapps' -or !(Test-Path -LiteralPath "$copy\.qr_isolated_copy")) {
    throw "Expected an isolated copy: $copy"
}
if (Get-Process dota2, Quest -ErrorAction SilentlyContinue) { throw 'Dota or Quest already running' }
$bin = Join-Path $copy 'game\bin\win64'
$arguments = @('-tools', '-addon', 'quest_range', '-insecure', '-dx11', '-novid', '-condebug',
    '-windowed', '-noborder', '-w', '1664', '-h', '1664',
    '+sv_cheats', '1', '+engine_no_focus_sleep', '0', '+mat_vsync', '0', '+mat_viewportscale', '1',
    '+r_depth_of_field', '0', '+r_dota_fxaa', '0', '+r_texturefilteringquality', '5',
    '+r_texture_stream_mip_bias', '0', '+r_texture_lod_scale', '2',
    '+sc_allow_dithered_lod', '0', '+sc_force_lod_level', '0', '+sc_instanced_mesh_lod_bias', '0',
    '+r_dota_normal_maps', '1', '+r_dota_allow_parallax_mapping', '1',
    '+r_deferred_specular', '1', '+r_deferred_specular_bloom', '1', '+r_ssao', '1',
    '+r_dota_allow_highquality_shadows', '1', '+cl_globallight_shadow_mode', '2',
    '+r_grass_quality', '2', '+r_dota_allow_wind_on_trees', '1', '+dota_cheap_water', '0',
    '+fog_override', '1', '+fog_enable', '0', '+fog_override_enable', '0',
    '+r_deferred_height_fog', '0', '+r_dota_clouds', '0', '+r_dota_render_2d_skybox', '0',
    '+r_drawskybox', '0', '+r_farz', '5500',
    '+dota_launch_custom_game', 'quest_range', 'dota')
if ($Client) {
    $Client = (Resolve-Path -LiteralPath $Client).Path
    $folder = Split-Path $Client
    foreach ($hero in 'juggernaut', 'drow_ranger', 'windrunner') {
        if (!(Test-Path -LiteralPath "$folder\Heroes\$hero.glb")) { throw "Missing model: $hero" }
    }
}
$game = Start-Process -FilePath "$bin\dota2.exe" -WorkingDirectory $bin -ArgumentList $arguments -PassThru
if (!$Client) { return $game }
if ($game.WaitForExit(3000)) { throw 'Dota copy exited at startup' }
$log = Join-Path $folder ('vr-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
Start-Process -FilePath $Client -ArgumentList '--attach-copy', ('"' + $copy + '"') -WorkingDirectory $folder -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError "$log.err" -Wait
