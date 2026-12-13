#Requires -Version 5.1
# SPDX-License-Identifier: CC0-1.0
# Exercise process handling with a local read-only program, never a real installer.
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../../packaging/install.ps1").ProviderPath
$tokens = $null
$issues = $null
$parsed = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$issues)
if ($issues.Count) { throw $issues[0] }
foreach ($name in 'Invoke-AASharpProcess','New-AASharpTimeout','Write-AASharpResult','Get-AASharpSkillSync','Test-AASharpLocalUpgrade') {
    $function = $parsed.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false)
    if (!$function) { throw "Missing $name" }
    . ([scriptblock]::Create($function.Extent.Text))
}
if (!(Test-AASharpLocalUpgrade ([pscustomobject]@{code='VERSION_CONFLICT'})) -or
    !(Test-AASharpLocalUpgrade ([pscustomobject]@{code='VERSION_CONFLICT';version_relation='newer'})) -or
    (Test-AASharpLocalUpgrade ([pscustomobject]@{code='DESKTOP_RUNNING';version_relation='newer'}))) {
    throw 'Local upgrade compatibility failed.'
}
foreach ($value in 'same','older','unknown','NEWER','',42,$null) {
    if (Test-AASharpLocalUpgrade ([pscustomobject]@{code='VERSION_CONFLICT';version_relation=$value})) {
        throw 'Do not repeat the installer for a non-upgrade.'
    }
}
$Json = $true
$skillSync = Get-AASharpSkillSync ([PSCustomObject]@{ skills=@{ updated=1; missing=0; preserved=1; path='ignored'; matched=-1 } })
$preview = Write-AASharpResult ([ordered]@{code='PREPARING'; ready=$false}) | ConvertFrom-Json
if ($preview.code -ne 'PREPARING' -or $preview.ready -or $preview.skill_sync.updated -ne 1 -or
    $preview.skill_sync.preserved -ne 1 -or $preview.skill_sync.path -or $preview.skill_sync.matched) {
    throw 'Short-client guide summary is incorrect.'
}
$uncertain = Write-AASharpResult (New-AASharpTimeout setup $true) | ConvertFrom-Json
if ($uncertain.code -ne 'RECEIPT_UNKNOWN' -or $uncertain.retryable -or $uncertain.skill_sync.updated -ne 1) {
    throw 'An accepted upgrade must not turn an unconfirmed setup into success.'
}
$skillSync = Get-AASharpSkillSync ([PSCustomObject]@{ doubao_skill='conflict'; path='ignored' })
$previous = Write-AASharpResult ([PSCustomObject]@{code='INSTALLED'; ready=$false}) | ConvertFrom-Json
if ($previous.skill_sync.doubao -ne 'conflict' -or $previous.path -or $previous.ready) {
    throw 'Older installer guide results were lost.'
}
$skillSync = $null
$hostFile = (Get-Process -Id $PID).Path
$probe = Join-Path ([IO.Path]::GetTempPath()) ("AA# timeout test " + [guid]::NewGuid().ToString('N') + '.ps1')
$log = "$probe.log"
try {
    [IO.File]::WriteAllText($probe, @'
param([string]$Action,[string]$Value)
if ($Action -eq 'slow') {
    [IO.File]::AppendAllText("$PSCommandPath.log","once")
    Start-Sleep -Seconds 3
    [IO.File]::AppendAllText("$PSCommandPath.log","-finished")
}
[Console]::WriteLine($Value)
if ($Action -eq 'fail') { exit 17 }
'@)
    $literal = 'C:\AA# mock\MAA & test (one).zip'
    $prefix = @('-NoProfile','-NonInteractive','-File',$probe)
    $ok = Invoke-AASharpProcess $hostFile ($prefix + @('ok',$literal)) 15000
    if ($ok.Output -cne $literal -or $ok.ExitCode -ne 0) { throw 'Native argument round trip failed.' }
    $failed = Invoke-AASharpProcess $hostFile ($prefix + @('fail','not-ready')) 15000
    if ($failed.Output -cne 'not-ready' -or $failed.ExitCode -ne 17) { throw 'Lost failure receipt.' }
    $expired = Invoke-AASharpProcess $hostFile ($prefix + @('slow','expired')) 0
    if ($null -ne $expired) { throw 'Expired request should have no receipt.' }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $slow = Invoke-AASharpProcess $hostFile ($prefix + @('slow','late')) 1000
    if ($null -ne $slow -or $timer.Elapsed.TotalSeconds -ge 2.8) { throw 'Did not return on timeout.' }
    foreach ($name in 'verify','status','install','upgrade','setup') {
        $result = New-AASharpTimeout $name ($name -in 'status','setup')
        if ($result.ready -or $result.ok -or $result.stage -ne $name) { throw 'Unexpected success.' }
        if ($name -in 'verify','status' -and (!$result.retryable -or $result.code -ne 'COMMAND_TIMEOUT')) {
            throw 'Read-only status should be safe to check again.'
        }
        if ($name -in 'install','upgrade' -and $null -ne $result.installed) { throw 'Unknown installation state.' }
        if ($name -in 'status','setup' -and !$result.installed) { throw 'Lost confirmed installation state.' }
        if ($name -in 'install','upgrade','setup' -and
            ($result.retryable -or $result.code -ne 'RECEIPT_UNKNOWN' -or $result.next_action -ne 'check_status')) {
            throw 'An uncertain write must not be retried.'
        }
    }
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    do {
        Start-Sleep -Milliseconds 150
        if ([IO.File]::Exists($log) -and [IO.File]::ReadAllText($log) -eq 'once-finished') { break }
    } while ([DateTime]::UtcNow -lt $deadline)
    if (![IO.File]::Exists($log) -or [IO.File]::ReadAllText($log) -ne 'once-finished') {
        throw 'The delayed native command was replayed or aborted.'
    }
    Write-Output "PowerShell $($PSVersionTable.PSVersion) preserved arguments and receipts, bounded a stalled call, no replay."
} finally {
    foreach ($path in $probe,$log) {
        if ([IO.File]::Exists($path)) { Remove-Item -LiteralPath $path -Force }
    }
}
