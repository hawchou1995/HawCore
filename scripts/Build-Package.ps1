[CmdletBinding()]
param(
    [string]$DotnetExe = 'dotnet',
    [string]$GTFO_DIR = $env:GTFO_DIR,
    [string]$GTFO_API_DLL = $env:GTFO_API_DLL,
    [string]$BuildOutputDirectory,
    [string]$Configuration = 'Release'
)

# HawCore Thunderstore package builder. Builds HawCore.dll against the local BepInEx pack, then
# zips the manifest, README, CHANGELOG, icon, BepInEx/plugins/HawCore/HawCore.dll and the
# EquipmentTimers runtime assets at BepInEx/plugins/HawCore/Assets/Audio/ (the adapter resolves
# its ready-sounds.json from the plugin directory next to HawCore.dll). It never publishes or
# installs anything.
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot 'HawCore.csproj'
$packageSource = Join-Path $projectRoot 'Thunderstore'
if ([string]::IsNullOrWhiteSpace($GTFO_DIR)) {
    $GTFO_DIR = 'C:\Program Files (x86)\Steam\steamapps\common\GTFO'
}
$GTFO_DIR = (Resolve-Path -LiteralPath $GTFO_DIR).Path
if ([string]::IsNullOrWhiteSpace($BuildOutputDirectory)) {
    $BuildOutputDirectory = Join-Path $projectRoot ("bin\" + $Configuration)
}
$BuildOutputDirectory = [IO.Path]::GetFullPath($BuildOutputDirectory)
[IO.Directory]::CreateDirectory($BuildOutputDirectory) | Out-Null

foreach ($required in @(
    (Join-Path $GTFO_DIR 'BepInEx\core\BepInEx.Core.dll'),
    (Join-Path $GTFO_DIR 'BepInEx\core\BepInEx.Unity.IL2CPP.dll')
)) {
    if (-not (Test-Path -LiteralPath $required -PathType Leaf)) { throw "Required local BepInEx assembly is missing: $required" }
}

if ([string]::IsNullOrWhiteSpace($GTFO_API_DLL) -or -not (Test-Path -LiteralPath $GTFO_API_DLL -PathType Leaf)) { throw 'Pass -GTFO_API_DLL pointing to GTFO-API 0.6.1.' }
$GTFO_API_DLL = (Resolve-Path -LiteralPath $GTFO_API_DLL).Path
$outputPath = $BuildOutputDirectory.TrimEnd('\') + '\'
# The package ships a single DLL without a PDB; DebugType=none keeps the compiler from embedding the
# build machine's absolute PDB path in the PE debug directory (RSDS).
& $DotnetExe build $projectFile --configuration $Configuration --verbosity minimal "-p:GTFO_DIR=$GTFO_DIR" "-p:GTFO_API_DLL=$GTFO_API_DLL" "-p:OutputPath=$outputPath" "-p:DebugType=none" "-p:DebugSymbols=false" "-p:Deterministic=true"
if ($LASTEXITCODE -ne 0) { throw "HawCore build failed with exit code $LASTEXITCODE" }
$pluginDll = Join-Path $BuildOutputDirectory 'HawCore.dll'
if (-not (Test-Path -LiteralPath $pluginDll -PathType Leaf)) { throw "Build did not produce $pluginDll" }

# EquipmentTimers 1.1.25 links these two files as None CopyToOutputDirectory=PreserveNewest, so a
# normal build puts them at <OutputPath>\Assets\Audio. They must ship beside the DLL, not at the
# package root; missing here means the build output is stale or the targets import broke.
$audioSourceDir = Join-Path $BuildOutputDirectory 'Assets\Audio'
$audioFiles = @('ready-sounds.json', 'README.txt')
foreach ($audioName in $audioFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $audioSourceDir $audioName) -PathType Leaf)) {
        throw "Build did not produce EquipmentTimers asset $audioName under $audioSourceDir"
    }
}

$manifestPath = Join-Path $packageSource 'manifest.json'
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$pluginContract = Get-Content -LiteralPath (Join-Path $projectRoot 'PluginContract.cs') -Raw -Encoding UTF8
$pluginVersion = [regex]::Match($pluginContract, 'Version\s*=\s*"([^"]+)"').Groups[1].Value
$csprojVersion = [regex]::Match((Get-Content -LiteralPath $projectFile -Raw -Encoding UTF8), '<Version>([^<]+)</Version>').Groups[1].Value
$assemblyVersion = [regex]::Match((Get-Content -LiteralPath $projectFile -Raw -Encoding UTF8), '<AssemblyVersion>([^<]+)</AssemblyVersion>').Groups[1].Value
$fileVersion = [regex]::Match((Get-Content -LiteralPath $projectFile -Raw -Encoding UTF8), '<FileVersion>([^<]+)</FileVersion>').Groups[1].Value
$expectedAssemblyVersion = $pluginVersion + '.0'
if ($assemblyVersion -ne $expectedAssemblyVersion -or $fileVersion -ne $expectedAssemblyVersion) {
    throw "HawCore.csproj AssemblyVersion/FileVersion must be $expectedAssemblyVersion for version $pluginVersion, got '$assemblyVersion' / '$fileVersion'."
}
if ($manifest.name -ne 'HawCore' -or $manifest.version_number -ne $pluginVersion -or $pluginVersion -ne $csprojVersion) {
    throw "Thunderstore package name/version mismatch: manifest '$($manifest.name) $($manifest.version_number)', plugin 'HawCore $pluginVersion', csproj '$csprojVersion'."
}
if ($manifest.dependencies.Count -ne 2 -or $manifest.dependencies -notcontains 'BepInEx-BepInExPack_GTFO-3.2.4' -or $manifest.dependencies -notcontains 'GTFOModding-GTFO_API-0.6.1') {
    throw 'HawCore package must declare the BepInEx GTFO pack and GTFO_API 0.6.1.'
}
if ($manifest.description.Length -gt 256) {
    throw "Thunderstore rejects a manifest description longer than 256 characters; this one is $($manifest.description.Length)."
}

$artifactDir = Join-Path $projectRoot 'artifacts'
New-Item -ItemType Directory -Force -Path $artifactDir | Out-Null
$zipPath = Join-Path $artifactDir ("HawCore-" + $manifest.version_number + ".zip")
if (Test-Path -LiteralPath $zipPath -PathType Leaf) { Remove-Item -LiteralPath $zipPath -Force }

$requiredFiles = @(
    (Join-Path $packageSource 'manifest.json'),
    (Join-Path $packageSource 'README.md'),
    (Join-Path $packageSource 'CHANGELOG.md'),
    (Join-Path $packageSource 'icon.png')
)
foreach ($file in $requiredFiles) {
    if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required package input is missing: $file" }
}

$scratchBase = if (-not [string]::IsNullOrWhiteSpace($env:PI_SCRATCH_DIR)) { $env:PI_SCRATCH_DIR } else { [IO.Path]::GetTempPath() }
$scratchBase = [IO.Path]::GetFullPath($scratchBase)
[IO.Directory]::CreateDirectory($scratchBase) | Out-Null
$stage = Join-Path $scratchBase ('hawcore-package-stage-' + [guid]::NewGuid().ToString('N'))
$stage = [IO.Path]::GetFullPath($stage)
$pluginStage = Join-Path $stage 'BepInEx\plugins\HawCore'
$audioStage = Join-Path $pluginStage 'Assets\Audio'
New-Item -ItemType Directory -Path $audioStage | Out-Null

$allowedMembers = @(
    'manifest.json', 'README.md', 'CHANGELOG.md', 'icon.png',
    'BepInEx/plugins/HawCore/HawCore.dll',
    'BepInEx/plugins/HawCore/Assets/Audio/ready-sounds.json',
    'BepInEx/plugins/HawCore/Assets/Audio/README.txt'
)

# Map every package member to its current source file so the staged bytes, zip entries and
# readback are checked against the live inputs instead of pinned hash literals.
$stageSources = @{}
foreach ($file in $requiredFiles) {
    $memberName = [IO.Path]::GetFileName($file)
    Copy-Item -LiteralPath $file -Destination (Join-Path $stage $memberName)
    $stageSources[$memberName] = $file
}
Copy-Item -LiteralPath $pluginDll -Destination (Join-Path $pluginStage 'HawCore.dll')
$stageSources['BepInEx/plugins/HawCore/HawCore.dll'] = $pluginDll
$audioHashes = @{}
foreach ($audioName in $audioFiles) {
    $sourceAudio = Join-Path $audioSourceDir $audioName
    Copy-Item -LiteralPath $sourceAudio -Destination (Join-Path $audioStage $audioName)
    $audioHashes[$audioName] = (Get-FileHash -LiteralPath $sourceAudio -Algorithm SHA256).Hash
    $stageSources['BepInEx/plugins/HawCore/Assets/Audio/' + $audioName] = $sourceAudio
}

# Replay foundation assets are owned by HawCore and remain beside its DLL.
$foundationDir = Join-Path $packageSource 'ReplayFoundation'
$foundationFiles = @(Get-ChildItem -LiteralPath $foundationDir -File -Recurse)
if ($foundationFiles.Count -eq 0) { throw 'Missing Replay foundation assets.' }
foreach ($file in $foundationFiles) {
    $relative = $file.FullName.Substring($foundationDir.Length + 1).Replace('\', '/')
    $member = 'BepInEx/plugins/HawCore/' + $relative
    if ($allowedMembers -contains $member -or $relative -match '\.dll$') { throw "Unexpected foundation member: $relative" }
    $dest = Join-Path $pluginStage $relative
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
    Copy-Item -LiteralPath $file.FullName -Destination $dest
    $allowedMembers += $member
    $stageSources[$member] = $file.FullName
}

$sourceHashes = @{}
$stageHashes = @{}
foreach ($memberName in $allowedMembers) {
    if (-not $stageSources.ContainsKey($memberName)) { throw "Package member has no source file: $memberName" }
    $sourceFile = $stageSources[$memberName]
    if (-not (Test-Path -LiteralPath $sourceFile -PathType Leaf)) { throw "Package source is missing: $sourceFile" }
    $sourceHashes[$memberName] = (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash
}
foreach ($file in Get-ChildItem -LiteralPath $stage -File -Recurse) {
    $rel = $file.FullName.Substring($stage.Length + 1).Replace('\', '/')
    if ($allowedMembers -notcontains $rel) { throw "Unexpected package member: $rel" }
    $stageHashes[$rel] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ($stageHashes[$rel] -ne $sourceHashes[$rel]) { throw "Staged member hash differs from source: $rel" }
}
foreach ($memberName in $allowedMembers) {
    if (-not $stageHashes.ContainsKey($memberName)) { throw "Package member was not staged: $memberName" }
}
if (@($stageHashes.Keys | Where-Object { $_ -match '\.dll$' }).Count -ne 1) {
    throw 'Package must contain exactly one DLL (HawCore.dll); embedded modules ship inside it.'
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($rel in $allowedMembers) {
        $sourceFile = Join-Path $stage ($rel.Replace('/', '\'))
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $sourceFile, $rel, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
}
finally { $archive.Dispose() }

$check = [IO.Compression.ZipFile]::OpenRead($zipPath)
try {
    $actual = @($check.Entries | ForEach-Object { $_.FullName } | Sort-Object)
    $expected = @($allowedMembers | Sort-Object)
    if (Compare-Object -ReferenceObject $expected -DifferenceObject $actual) {
        throw 'Package archive contents do not match the expected member set.'
    }
    foreach ($entry in $check.Entries) {
        $stream = $entry.Open()
        try {
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $actualHash = ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-', '') }
            finally { $sha.Dispose() }
        }
        finally { $stream.Dispose() }
        if ($actualHash -ne $stageHashes[$entry.FullName]) { throw "ZIP member hash mismatch: $($entry.FullName)" }
    }
}
finally { $check.Dispose() }

# Audio assets are verified against their live sources; no fixed hash literal is pinned so
# regenerated or updated ready-sounds files remain packable.
foreach ($audioName in $audioFiles) {
    $member = 'BepInEx/plugins/HawCore/Assets/Audio/' + $audioName
    if ($stageHashes[$member] -ne $sourceHashes[$member] -or $audioHashes[$audioName] -ne $sourceHashes[$member]) {
        throw "Packaged audio asset does not match its source: $member"
    }
}

$sha256 = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
Write-Host "PACKAGE=$zipPath"
Write-Host "PACKAGE_SHA256=$sha256"
Write-Host "READY_SOUNDS_SHA256=$($audioHashes['ready-sounds.json'])"
Write-Host "PACKAGE_MEMBERS=$($allowedMembers.Count)"
Write-Host "ZIP_READBACK=PASS;MEMBERS=$($allowedMembers.Count);DLLS=1"
Write-Host "SHA256=$sha256"
