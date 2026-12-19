param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$GameHelperTag,
    [Parameter(Mandatory)][string]$Repository,
    [string]$GameHelperRoot
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Get-ChildItem "$root/Source/*.csproj" -File | Select-Object -First 1
$name = $project.BaseName
if (!$GameHelperRoot) {
    $download = Join-Path $env:RUNNER_TEMP 'gamehelper-host'
    New-Item -ItemType Directory -Path $download -Force | Out-Null
    gh release download $GameHelperTag --repo Gordin/GameHelper2 --pattern 'GameHelper2_*.zip' --dir $download
    if ($LASTEXITCODE -ne 0) { throw 'GameHelper download failed' }
    $hostZip = Get-ChildItem $download -Filter '*.zip' | Select-Object -First 1
    Expand-Archive $hostZip.FullName -DestinationPath "$download/extracted"
    $GameHelperRoot = (Get-ChildItem "$download/extracted" -Recurse -Filter 'GameHelper.dll' | Select-Object -First 1).DirectoryName
}
$hostVersion = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $GameHelperRoot 'GameHelper.dll')).Version.ToString(3)
if ("v$hostVersion" -ne $GameHelperTag) { throw 'GameHelper version mismatch' }
dotnet build $project.FullName -c Release "-p:GameHelperRoot=$GameHelperRoot" "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw "Build failed: $name" }
$output = Join-Path $root 'dist'
$stage = Join-Path $output ("package-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage -Force | Out-Null
$dll = "$root/Source/bin/Release/net10.0-windows/$name.dll"
if ([Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString(3) -ne $Version) { throw 'Plugin version mismatch' }
Copy-Item $dll $stage
if (Test-Path "$root/Localization") { Copy-Item "$root/Localization" $stage -Recurse }
$descriptions = @{
    LootValuePlus = 'Market prices, Ritual and Runeshape rewards, stash and backpack totals.'
    RemnantRunes = 'Expedition rune priorities and propagation recipe guidance.'
    AffinityFlow = 'Configurable inventory-to-stash transfers, category filters, named destinations and affinity routing.'
}
$manifest = [ordered]@{name=$name; version=$Version; repository="https://github.com/$Repository"; gameHelper=@{min=$hostVersion}; description=$descriptions[$name]}
if ($name -eq 'LootValuePlus') { $manifest.conflicts = @('RitualHelper','LootValue','LootValueTest') }
if ($name -eq 'AffinityFlow') { $manifest.conflicts = @('Stashie') }
$manifest | ConvertTo-Json -Depth 5 | Set-Content "$stage/plugin.json" -Encoding utf8NoBOM
Copy-Item "$stage/plugin.json" "$output/plugin.json"
Compress-Archive -Path "$stage/*" -DestinationPath "$output/$name-v$Version.zip" -CompressionLevel Optimal -Force
