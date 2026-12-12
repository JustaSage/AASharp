#requires -Version 7.2
# SPDX-License-Identifier: CC0-1.0
# Builds a reviewed commit only. Never uploads, generates keys, or prints private key material.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$KeyPath,
    [Parameter(Mandatory)][ValidateRange(1, [long]::MaxValue)][long]$Sequence,
    [string]$Dotnet='dotnet',
    [string]$Destination
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$rev = git -C $root rev-parse --verify HEAD
if ($LASTEXITCODE -ne 0 -or $rev -cnotmatch '^[0-9a-f]{40}$') { throw 'No verified source revision' }
$keyFile = (Resolve-Path -LiteralPath $KeyPath).Path
if ($keyFile.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Keep signing keys outside the source checkout' }
if (!$Destination) { $Destination = Join-Path $root "dist/win-release/$Sequence" }
$dest = [IO.Path]::GetFullPath($Destination)
if (Test-Path -LiteralPath $dest) { throw 'Choose a new output directory' }
$build = Join-Path ([IO.Path]::GetTempPath()) ('AASharp-' + [Guid]::NewGuid().ToString('N'))
$output = Join-Path $build 'assets'
[void][IO.Directory]::CreateDirectory($output)
$srcZip = Join-Path $output "AASharp-source-$rev.zip"
git -C $root archive --format=zip "--output=$srcZip" $rev
if ($LASTEXITCODE -ne 0) { throw 'Source archive failed' }
$source = Join-Path $build 'source'
[IO.Compression.ZipFile]::ExtractToDirectory($srcZip,$source)
$csproj = Join-Path $source 'maa-arknights-assistant/cli/AASharp.csproj'
$version = ([xml][IO.File]::ReadAllText($csproj)).Project.PropertyGroup.Version
if ($version -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid version' }
$key = [Security.Cryptography.ECDsa]::Create()
try {
    $key.ImportFromPem([IO.File]::ReadAllText($keyFile))
    if ($key.ExportParameters($false).Curve.Oid.Value -ne '1.2.840.10045.3.1.7') { throw 'Expected a P-256 key' }
    $public = [Convert]::ToBase64String($key.ExportSubjectPublicKeyInfo())
    $hash = [Security.Cryptography.HashAlgorithmName]::SHA256
    $format = [Security.Cryptography.DSASignatureFormat]::IeeeP1363FixedFieldConcatenation
    foreach ($arch in 'x64','arm64') {
        $stage = Join-Path $build "win-$arch"
        & $Dotnet publish $csproj -r "win-$arch" -c Release --self-contained true -o $stage "-p:SourceRevisionId=$rev" "-p:AASharpUpdateKey=$public" "-p:AASharpSequence=$Sequence"
        if ($LASTEXITCODE -ne 0) { throw "Publish failed for $arch" }
        & (Join-Path $source 'tests/windows/check_distribution.ps1') -Architecture $arch -Dotnet $Dotnet
        $file = Join-Path $output "AASharp-Setup-win-$arch.exe"
        [IO.File]::Copy((Join-Path $stage 'aa#.exe'),$file,$false)
        $binary = Get-Item -LiteralPath $file
        if ($binary.VersionInfo.ProductName -cne 'AA#' -or $binary.VersionInfo.ProductVersion -cne "$version+$rev") { throw 'Version stamp mismatch' }
        $record = [ordered]@{
            schema=1; sequence=$Sequence; arch=$arch; version="$version+$rev"; tag="v$version"; source=$rev
            size=$binary.Length; sha256=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        }
        $bytes = [Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Compress))
        $signature = $key.SignData($bytes,$hash,$format)
        if (!$key.VerifyData($bytes,$signature,$hash,$format)) { throw 'Signature check failed' }
        $envelope = [ordered]@{payload=[Convert]::ToBase64String($bytes);signature=[Convert]::ToBase64String($signature)}
        [IO.File]::WriteAllText((Join-Path $output "AASharp-win-$arch.json"),($envelope | ConvertTo-Json -Compress))
    }
    & (Join-Path $source 'packaging/Write-ReleaseNotices.ps1') -Destination $output -Revision $rev
    $checksums = Get-ChildItem -LiteralPath $output -File | Sort-Object Name | ForEach-Object {
        (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name
    }
    [IO.File]::WriteAllLines((Join-Path $output 'SHA256SUMS'), [string[]]$checksums)
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($dest))
    Copy-Item -LiteralPath $output -Destination $dest -Recurse
    Write-Output "Staged v$version at $dest. Verify both architectures and host acceptance before promotion."
} finally {
    $key.Dispose()
    if ((Test-Path -LiteralPath (Join-Path $dest 'SHA256SUMS')) -and
        [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($build)) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($build) -cmatch '^AASharp-[0-9a-f]{32}$') {
        Remove-Item -LiteralPath $build -Recurse -Force
    }
}
