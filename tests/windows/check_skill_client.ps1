#Requires -Version 5.1
# SPDX-License-Identifier: CC0-1.0
# With no arguments this only parses documented examples. Runtime tests are
# restricted to a disposable installation from check_skill_upgrade.py.
[CmdletBinding()]
param([string] $FixtureGuide)
$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path -LiteralPath "$PSScriptRoot/../..").ProviderPath
$guide = 'maa-arknights-assistant/SKILL.md'
$source = [IO.File]::ReadAllText((Join-Path $repository $guide)).Replace("`r`n","`n")
$pattern = '(?ms)^```powershell[ \t]*\r?\n(.+?)\r?\n```[ \t]*\r?$'
function Read-GuidePowerShell([string] $Document, [string] $Label) {
    $blocks = [regex]::Matches($Document,$pattern)
    if (!$blocks.Count -or $blocks.Count -ne [regex]::Matches($Document,'(?m)^```powershell\b').Count) {
        throw "Missing or unterminated PowerShell example in $Label"
    }
    foreach ($block in $blocks) {
        $code = $block.Groups[1].Value
        $issues = $null
        $tokens = $null
        $null = [Management.Automation.Language.Parser]::ParseInput($code,[ref]$tokens,[ref]$issues)
        if ($issues.Count) { throw "Invalid $Label example at line $($issues[0].Extent.StartLineNumber): $($issues[0].ErrorId)" }
        $code
    }
}
$snippet = @(Read-GuidePowerShell $source $guide)
if ($snippet.Count -ne 1 -or !$snippet[0].EndsWith("} 'maa_desktop_status' '{}'")) { throw 'Unexpected guide template.' }
foreach ($doc in 'README.md','INSTALL.md','maa-arknights-assistant/references/native-mcp.md') {
    $null = Read-GuidePowerShell ([IO.File]::ReadAllText((Join-Path $repository $doc))) $doc
}
if (!$FixtureGuide) {
    Write-Output "PowerShell $($PSVersionTable.PSVersion) parsed the full guide and all onboarding examples."
    return
}
if (!$env:MAA_BRIDGE_DIR) { throw 'Missing isolated fixture.' }
$base = (Resolve-Path -LiteralPath $env:MAA_BRIDGE_DIR).ProviderPath
$file = (Resolve-Path -LiteralPath $FixtureGuide).ProviderPath
if (!$file.StartsWith((Join-Path $base 'fixture-home\'),[StringComparison]::OrdinalIgnoreCase) -or
    [IO.File]::ReadAllText($file).Replace("`r`n","`n") -cne $source) { throw 'Expected a pristine isolated guide.' }
$manifest = Join-Path $base 'Programs\AASharp\current.json'
$before = [IO.File]::ReadAllText($manifest)
$record = $before | ConvertFrom-Json
$candidate = Join-Path $base "Programs\AASharp\versions\$($record.sha256)\aa#.exe"
if ($record.sha256 -cnotmatch '\A[a-f0-9]{64}\z' -or $record.path -ine $candidate -or
    !(& $candidate --bundle-info | ConvertFrom-Json).fixture) { throw 'Use the AA# test build only.' }
# Change only the root used by the installed template, never its validation.
$location = "[Environment]::GetFolderPath('LocalApplicationData')"
if ([regex]::Matches($snippet[0],[regex]::Escape($location)).Count -ne 1) { throw 'Unexpected install root.' }
$template = $snippet[0].Replace($location,'$env:MAA_BRIDGE_DIR')
function Invoke-GuideCase([string] $Invocation) {
    $root = 'keep caller settings'
    $previousEncoding = $OutputEncoding
    $PSNativeCommandUseErrorActionPreference = $true
    $program = $template.Replace("'maa_desktop_status' '{}'",$Invocation)
    $lines = @(. ([scriptblock]::Create($program)))
    if ($lines.Count -ne 1 -or $root -ne 'keep caller settings' -or
        $previousEncoding -ne $OutputEncoding -or !$PSNativeCommandUseErrorActionPreference) {
        throw 'The template leaked caller settings or lost the single JSON response.'
    }
    return ($lines[0] | ConvertFrom-Json)
}
$status = Invoke-GuideCase "'maa_desktop_status' '{}'"
if ($status.ok -or $status.code -ne 'DESKTOP_REQUIRED') { throw 'Offline status was lost.' }
$query = -join ([char[]](0x5e94,0x7528,0x4fdd,0x6d3b))
$docs = Invoke-GuideCase ("'maa_docs' '{`"query`":`"" + $query + "`"}'")
$section = -join ([char[]](0x89e6,0x63a7,0x589e,0x5f3a))
if (!$docs.ok -or !$docs.hits.Count -or !$docs.hits[0].section.Contains($section)) {
    throw 'The UTF-8 query did not return the expected Chinese manual section.'
}
$invalid = Invoke-GuideCase "'maa_status' '{`"view`":`"wrong`"}'"
if ($invalid.ok -ne $false -or !$invalid.error) { throw 'Invalid tool arguments were not rejected.' }
# Supply bad records in a separate directory, leaving the live fixture pointer alone.
function Assert-InvalidGuideRecord {
    $badRoot = Join-Path $base 'guide-negative'
    $badApp = Join-Path $badRoot 'Programs\AASharp'
    $testFile = Join-Path $badApp "versions\$($record.sha256)\aa#.exe"
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($testFile))
    [IO.File]::WriteAllText($testFile,'invalid fixture')
    $template = $snippet[0].Replace($location,'$badRoot')
    foreach ($case in @(
        @{ path=$testFile; sha256=@($record.sha256); message='Invalid AA# installation' }
        @{ path=$testFile; sha256=$record.sha256+"`n"; message='Invalid AA# installation' }
        @{ path=$testFile+'.other'; sha256=$record.sha256; message='Invalid AA# path' }
        @{ path=$testFile; sha256=$record.sha256; message='Invalid AA# installation' }
    )) {
        [IO.File]::WriteAllText((Join-Path $badApp 'current.json'),($case | ConvertTo-Json))
        try {
            $null = Invoke-GuideCase "'maa_desktop_status' '{}'"
            throw 'Invalid installation accepted.'
        } catch {
            if ($_.Exception.Message -cne $case.message) { throw }
        }
    }
}
Assert-InvalidGuideRecord
if ([IO.File]::ReadAllText($manifest) -cne $before -or
    (Test-Path -LiteralPath (Join-Path $base 'workflow.json')) -or
    (Test-Path -LiteralPath (Join-Path $base 'Programs\AASharp\MAA'))) {
    throw 'A read-only guide check changed the installation or started a task.'
}
Write-Output 'Installed guide verified offline status, UTF-8 results, invalid input and four damaged installs.'
