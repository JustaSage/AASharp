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
if ([Text.Encoding]::UTF8.GetByteCount($source.Replace("`n","`r`n")) -gt 16384) {
    throw 'The guide would not be recognized by a Windows upgrade.'
}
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
function Assert-GuideDelivery {
    # Only replace the process object and the wait budget. This test never
    # launches a program, even if the timeout or the input guard regresses.
    Add-Type -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
public sealed class GuideClientProbe : IDisposable {
    public static int Attempts;
    public static string Mode;
    public static ManualResetEventSlim Release = new ManualResetEventSlim();
    public static ManualResetEventSlim Closed = new ManualResetEventSlim();
    public static MemoryStream Sent;
    public ProcessStartInfo StartInfo { get; } = new ProcessStartInfo();
    public StreamWriter StandardInput { get; } = new StreamWriter(Sent = new MemoryStream());
    public StreamReader StandardOutput { get; } = new StreamReader(new MemoryStream(
        System.Text.Encoding.UTF8.GetBytes(Mode=="broken" ? "{bad json}" : "")));
    public StreamReader StandardError { get; } = new StreamReader(new MemoryStream());
    public bool Start() {
        Interlocked.Increment(ref Attempts);
        if (Mode=="blocked") Release.Wait(7000);
        if (Mode=="denied") throw new System.ComponentModel.Win32Exception(5,"private probe details");
        return Mode!="unavailable";
    }
    public void Dispose() { Closed.Set(); }
}
'@
    $replacements = @{'[Diagnostics.Process]::new()'='[GuideClientProbe]::new()';'$launch.Wait(30000)'='$launch.Wait(1300)'}
    foreach ($key in $replacements.Keys) {
        if ([regex]::Matches($template,[regex]::Escape($key)).Count -ne 1) { throw 'Review the guide probe.' }
        $template=$template.Replace($key,$replacements[$key])
    }
    foreach ($mode in 'blocked','denied','unavailable','lost','broken') {
        [GuideClientProbe]::Attempts=0
        [GuideClientProbe]::Mode=$mode
        [GuideClientProbe]::Closed.Reset()
        $timer=[Diagnostics.Stopwatch]::StartNew()
        try {
            $result=Invoke-GuideCase "'maa_docs' '{`"query`":`"a''b`"}'"
        } finally { [GuideClientProbe]::Release.Set() }
        if ($timer.ElapsedMilliseconds -gt 6000 -or ![GuideClientProbe]::Closed.Wait(3000) -or
            [GuideClientProbe]::Attempts -ne 1 -or $result.ok -or $result.retryable -ne $false) {
            throw "A delayed launch blocked the caller, leaked the client or repeated the request. $mode"
        }
        $wire=[Text.Encoding]::UTF8.GetString([GuideClientProbe]::Sent.ToArray())
        if ($mode -notin 'lost','broken' -and $wire.Length) { throw 'Payload delivered despite failed launch.' }
        switch ($mode) {
            'blocked' { if ($result.code -ne 'COMMAND_TIMEOUT' -or $result.submitted -ne $false) { throw 'Timeout lost.' } }
            'denied' { if ($result.code -ne 'PERMISSION_DENIED' -or $result.next_action -ne 'review_host_policy' -or
                ($result | ConvertTo-Json) -match 'private probe') { throw 'Denial lost or improperly disclosed.' } }
            'unavailable' { if ($result.code -ne 'CLIENT_UNAVAILABLE' -or $result.submitted -ne $false) { throw 'Invalid start.' } }
            { $_ -in 'lost','broken' } { if ($result.code -ne 'RECEIPT_UNKNOWN' -or $result.next_action -ne 'check_status' -or
                $wire -cne '{"query":"a''b"}') { throw 'Unknown receipt or payload changed.' } }
        }
    }
    try {
        $null=Invoke-GuideCase "'maa_docs extra' '{}'"
        throw 'Unexpected extra argument accepted.'
    } catch { if ($_.Exception.Message -ne 'Invalid AA# tool name') { throw } }
    if ([GuideClientProbe]::Attempts -ne 1) { throw 'A malformed tool name reached the client.' }
}
Assert-GuideDelivery
if ([IO.File]::ReadAllText($manifest) -cne $before -or
    (Test-Path -LiteralPath (Join-Path $base 'workflow.json')) -or
    (Test-Path -LiteralPath (Join-Path $base 'Programs\AASharp\MAA'))) {
    throw 'A read-only guide check changed the installation or started a task.'
}
Write-Output 'Installed guide verified offline status, UTF-8 results, invalid input and four damaged installs.'
Write-Output 'Late or denied launches received no bytes. A missing receipt did not cause a replay.'
