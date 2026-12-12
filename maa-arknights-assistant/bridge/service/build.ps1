# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
# Build only. This script never invokes the installer or service controller.
param(
    [string]$Dotnet = 'dotnet',
    [ValidateSet('x64')][string]$Architecture = 'x64',
    [string]$WixBin = "${env:ProgramFiles(x86)}\WiX Toolset v3.11\bin"
)
$ErrorActionPreference = 'Stop'
$rid = "win-$Architecture"
$out = Join-Path $PSScriptRoot "bin/Release/net10.0-windows/$rid"
$publish = Join-Path $out 'publish'
& $Dotnet publish "$PSScriptRoot/AASharpHealth.csproj" -c Release -r $rid --self-contained true --nologo
if ($LASTEXITCODE) { throw 'Health package publish failed.' }
$wixLicense=(Resolve-Path -LiteralPath "$WixBin/../LICENSE.TXT").ProviderPath
& "$WixBin/candle.exe" -nologo -arch $Architecture "-dPublishDir=$publish" "-dProjectDir=$PSScriptRoot" "-dWixLicense=$wixLicense" -out "$out/Health.wixobj" "$PSScriptRoot/Health.wxs"
if ($LASTEXITCODE) { throw 'WiX compilation failed.' }
& "$WixBin/light.exe" -nologo -ext WixUIExtension -sval -out "$out/AASharp-Health-$rid.msi" "$out/Health.wixobj"
if ($LASTEXITCODE) { throw 'WiX linking failed.' }
Get-FileHash -LiteralPath "$out/AASharp-Health-$rid.msi" -Algorithm SHA256
