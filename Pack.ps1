[CmdletBinding()]
param([string] $Source = 'https://api.nuget.org/v3/index.json')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$cache = Join-Path $PSScriptRoot '.packages'
$publish = Join-Path $PSScriptRoot 'out\single'
$target = Join-Path $PSScriptRoot 'out\Quest-Range-Local.zip'
$heroes = 'juggernaut', 'drow_ranger', 'windrunner'
foreach ($hero in $heroes) {
    if (!(Test-Path -LiteralPath "$PSScriptRoot\out\Heroes\$hero.glb")) {
        throw 'Prepare local Workshop assets first: uv run BuildHands.py "$HOME/Downloads"'
    }
}
dotnet publish "$PSScriptRoot\Quest\Quest.csproj" -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true "-p:RestorePackagesPath=$cache" `
    --source $Source -o $publish
if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

[xml]$project = Get-Content -LiteralPath "$PSScriptRoot\Quest\Quest.csproj" -Raw
$runtime = $project.Project.ItemGroup.FrameworkReference.RuntimeFrameworkVersion
$licenses = Join-Path $cache "microsoft.netcore.app.runtime.win-x64\$runtime"
$files = [ordered]@{
    'Quest Range.exe' = "$publish\Quest.exe"
    'START.txt' = "$PSScriptRoot\START.txt"
    'AGENTS.md' = "$PSScriptRoot\distribution\AGENTS.md"
    'agent.md' = "$PSScriptRoot\agent.md"
    'Licenses/StereoKit.txt' = "$PSScriptRoot\StereoKit-LICENSE.txt"
    'Licenses/DotNet.txt' = "$licenses\LICENSE.TXT"
    'Licenses/ThirdParty.txt' = "$licenses\THIRD-PARTY-NOTICES.TXT"
}
foreach ($hero in $heroes) {
    $files["Heroes/$hero.glb"] = "$publish\Heroes\$hero.glb"
}
$temp = Join-Path $publish ("package-" + [Guid]::NewGuid().ToString('N') + '.zip')
$zip = [IO.Compression.ZipFile]::Open($temp, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($entry in $files.GetEnumerator()) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entry.Value, $entry.Key)
    }
} finally { $zip.Dispose() }
Copy-Item -LiteralPath $temp -Destination $target -Force
Remove-Item -LiteralPath $temp
Get-FileHash -LiteralPath $target | Format-List Path, Hash
