#Requires -Version 7.2
# SPDX-License-Identifier: CC0-1.0
# Inspect a finished build without loading the target assembly or starting MAA.
param(
    [string] $Dotnet = 'dotnet',
    [ValidateSet('x64','arm64')][string] $Architecture = 'x64',
    [ValidateSet('Release','Debug')][string] $Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../../maa-arknights-assistant").ProviderPath

function Get-AAProjectItems([string] $Project, [string[]] $Properties = @()) {
    $output = & $Dotnet msbuild (Join-Path $source $Project) -nologo "-p:Configuration=$Configuration" @Properties `
        -getItem:Compile,EmbeddedResource -getProperty:TargetPath,PackageLicenseExpression
    if ($LASTEXITCODE) { throw "MSBuild failed for $Project" }
    return ($output | ConvertFrom-Json)
}

function Get-AAResourceHashes([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    $image = [Reflection.PortableExecutable.PEReader]::new($stream)
    try {
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($image)
        $block = $image.GetSectionData($image.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
        $digests = @{}
        foreach ($handle in $metadata.ManifestResources) {
            $item = $metadata.GetManifestResource($handle)
            $name = $metadata.GetString($item.Name)
            if (!$item.Implementation.IsNil -or $digests.ContainsKey($name)) { throw "Unexpected resource $name" }
            $reader = $block.GetReader([int]$item.Offset, $block.Length - [int]$item.Offset)
            $count = $reader.ReadInt32()
            if ($count -le 0) { throw "Empty resource $name" }
            $digests[$name] = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($reader.ReadBytes($count)))
        }
        return $digests
    } finally {
        $image.Dispose()
        $stream.Dispose()
    }
}

# The runtime notices come from restored packs inside a target. Evaluation
# alone would only see the files embedded directly by the project.
$cli = Get-AAProjectItems 'cli/AASharp.csproj' @("-p:RuntimeIdentifier=win-$Architecture", '-target:EmbedRuntimeNotices')
$hostProject = Get-AAProjectItems 'bridge/windows/MaaGuiBridge.csproj'
$service = Get-AAProjectItems 'bridge/service/AASharpHealth.csproj'
$shared = @($cli.Items.Compile | Where-Object { $_.Filename -notin 'DesktopUi','Mcp','McpProgress','Examples','SourceZip' } | ForEach-Object FullPath)
$expected = $shared + @(Get-ChildItem -LiteralPath "$source/bridge/windows" -File -Filter '*.cs' | ForEach-Object FullName)
if (Compare-Object $expected @($hostProject.Items.Compile.FullPath)) { throw 'Bridge source boundary changed.' }
if ($service.Properties.PackageLicenseExpression -ne 'CC0-1.0 OR AGPL-3.0-only' -or
    (Compare-Object @('Observation','HealthService') @($service.Items.Compile.Filename)) -or
    $service.Items.EmbeddedResource.Count -ne 0) { throw 'Review the standalone Health project.' }

foreach ($project in @($cli,$hostProject)) {
    if ($project.Properties.PackageLicenseExpression -ne 'AGPL-3.0-only') { throw 'Missing combined-work declaration.' }
    $resources = Get-AAResourceHashes $project.Properties.TargetPath
    if (Compare-Object @($resources.Keys) @($project.Items.EmbeddedResource.LogicalName) -CaseSensitive) {
        throw "Review added or missing resources in $($project.Properties.TargetPath)."
    }
    foreach ($item in $project.Items.EmbeddedResource) {
        if ($resources[$item.LogicalName] -ne (Get-FileHash -LiteralPath $item.FullPath).Hash) {
            throw "Embedded resource differs from source: $($item.LogicalName)"
        }
    }
    foreach ($key in 'licensing.md','MaaAccountLayout.json','MaaUpgrade.json','McpTools.json','notices/CC0-1.0.txt','notices/MAA-AGPL-3.0.txt') {
        if (!$resources.ContainsKey($key)) { throw "Missing $key" }
    }
    if ($project -eq $cli) {
        $standalone=Get-AAProjectItems '../tests/standalone/Standalone.csproj'
        $modulePaths=@($standalone.Items.Compile.FullPath)+@('README.md','Standalone.csproj','Export.toml' | ForEach-Object {
            [IO.Path]::GetFullPath((Join-Path $source "../tests/standalone/$_"))
        })
        $modulePaths+=@('LICENSE','LICENSES/CC0-1.0.txt','LICENSES/AGPL-3.0-only.txt' | ForEach-Object {
            [IO.Path]::GetFullPath((Join-Path $source "../$_"))
        })
        $embedded=@($cli.Items.EmbeddedResource | Where-Object {$_.LogicalName -like 'examples/*'} | ForEach-Object FullPath)
        if (Compare-Object $modulePaths $embedded) { throw 'Bundled examples differ from the standalone project.' }
        if ($resources['MaaGuiBridge.dll'] -ne (Get-FileHash -LiteralPath $hostProject.Properties.TargetPath).Hash) {
            throw 'The embedded bridge does not match this build.'
        }
        foreach ($key in 'dotnet-LICENSE.txt','dotnet-THIRD-PARTY-NOTICES.txt','dotnet-WindowsDesktop-LICENSE.txt','SimpleLauncher.txt') {
            if (!$resources.ContainsKey("notices/$key")) { throw "Missing $key" }
        }
    } elseif (!$resources.ContainsKey('AA.HostPage.xaml') -or @($resources.Keys -like 'examples/*').Count) {
        throw 'Review WPF view or sample resource boundary.'
    }
}
"win-$Architecture verified. $($shared.Count) of $($cli.Items.Compile.Count) CLI sources in the bridge. Embedded bridge, data, licenses and notices matched."
