#Requires -Version 7.2
# SPDX-License-Identifier: CC0-1.0
# Collect license documents from the matching source archive. Does not build,
# sign, run or upload either installer. Existing notices are never replaced.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')][string]$Revision
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$dest = (Resolve-Path -LiteralPath $Destination).ProviderPath
$rev = $Revision.ToLowerInvariant()
$repository = 'https://github.com/JustaSage/AASharp'
$licenses = @('AGPL-3.0-only.txt','CC0-1.0.txt')
foreach ($name in $licenses + 'SOURCE.txt') {
    if (Test-Path -LiteralPath (Join-Path $dest $name)) { throw "Notice already exists: $name" }
}
$archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $dest "AASharp-source-$rev.zip"))
try {
    $project = 'maa-arknights-assistant/cli/AASharp.csproj'
    $required = @($project, 'maa-arknights-assistant/bridge/windows/MaaGuiBridge.csproj',
        'maa-arknights-assistant/cli/MaaAccountLayout.json', 'maa-arknights-assistant/references/licensing.md',
        'REUSE.toml', 'BUILDING.md', 'LICENSE', 'LICENSES/AGPL-3.0-only.txt', 'LICENSES/CC0-1.0.txt')
    foreach ($name in $required) {
        if (@($archive.Entries | Where-Object { $_.FullName -ceq $name -and $_.Length -gt 0 }).Count -ne 1) {
            throw "Missing or duplicate source entry: $name"
        }
    }
    $reader = [IO.StreamReader]::new($archive.GetEntry($project).Open())
    try { $version = ([xml]$reader.ReadToEnd()).Project.PropertyGroup.Version }
    finally { $reader.Dispose() }
    if ($version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid source version' }
    foreach ($arch in 'x64','arm64') {
        $binary = Get-Item -LiteralPath (Join-Path $dest "AASharp-Setup-win-$arch.exe")
        if ($binary.VersionInfo.ProductName -cne 'AA#' -or $binary.VersionInfo.ProductVersion -cne "$version+$rev") {
            throw "Installer and source version differ for $arch"
        }
    }
    foreach ($name in $licenses) {
        $entry = $archive.GetEntry("LICENSES/$name")
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $dest $name), $false)
    }
}
finally { $archive.Dispose() }

$sourceNotice = @(
    "AA# $version+$rev"
    'Windows single-file program, setup executable and MaaGuiBridge.dll: AGPL-3.0-only.'
    'CC0-1.0 covers individually identified original material. See REUSE.toml in the source.'
    'Third-party components retain their respective terms. Run aa# --licenses for bundled notices.'
    "Corresponding source: AASharp-source-$rev.zip (included alongside both installers)"
    "Source mirror: $repository/archive/$rev.zip"
    "Build: $repository/blob/$rev/BUILDING.md"
    "Scope: $repository/blob/$rev/maa-arknights-assistant/references/licensing.md"
    'MAA is downloaded separately. See https://github.com/MaaAssistantArknights/MaaAssistantArknights'
)
[IO.File]::WriteAllLines((Join-Path $dest 'SOURCE.txt'), [string[]]$sourceNotice)
