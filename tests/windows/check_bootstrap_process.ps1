#Requires -Version 5.1
# SPDX-License-Identifier: CC0-1.0
# Exercise process handling with a local read-only program, never a real installer.
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../../packaging/install.ps1").ProviderPath
$tokens = $null
$issues = $null
$parsed = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$issues)
if ($issues.Count) { throw $issues[0] }
foreach ($name in 'Invoke-AASharpProcess','New-AASharpTimeout') {
    $function = $parsed.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $name
    }, $false)
    if (!$function) { throw "Missing $name" }
    . ([scriptblock]::Create($function.Extent.Text))
}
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
