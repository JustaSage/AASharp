#Requires -Version 5.1
# SPDX-License-Identifier: CC0-1.0
# Exercise process handling with a local read-only program, never a real installer.
$ErrorActionPreference = 'Stop'
$source = (Resolve-Path -LiteralPath "$PSScriptRoot/../../packaging/install.ps1").ProviderPath
$tokens = $null
$issues = $null
$parsed = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$issues)
if ($issues.Count) { throw $issues[0] }
foreach ($name in 'Invoke-AASharpProcess','New-AASharpTimeout','Write-AASharpResult','Get-AASharpSkillSync','Test-AASharpLocalUpgrade','Test-AASharpAccessDenied','New-AASharpAccessFailure','Test-AASharpPackage') {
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
foreach ($number in 5,740,1260,2) {
    try { throw [ComponentModel.Win32Exception]::new($number,'private path') }
    catch {
        if ((Test-AASharpAccessDenied $_) -ne ($number -ne 2)) { throw 'Wrong Win32 access classification.' }
        if ($number -ne 2) {
            $denial = New-AASharpAccessFailure upgrade $false $_
            if ($denial.win32_error -ne $number -or $null -ne $denial.installed -or $denial.retryable -or
                ($denial | ConvertTo-Json) -match 'private path') { throw 'Incorrect or unsafe denial receipt.' }
        }
    }
}
function Test-ReadDenied {
    function Get-Item { throw [UnauthorizedAccessException]::new('private file') }
    try { $null = Test-AASharpPackage 'denied' }
    catch { if (Test-AASharpAccessDenied $_) { return }; throw }
    throw 'A denied package read became a missing file.'
}
Test-ReadDenied
if (Test-AASharpPackage (Join-Path $PSScriptRoot ([guid]::NewGuid().ToString('N')))) {
    throw 'A missing file must not count as an installation.'
}
# Run the real script branches in memory. Replace process, package and
# pointer I/O in the test scope only. Never download or start an installer.
$stub = @'
function Test-AASharpPackage { return $true }
function Get-Content {
    if ($blocked -eq 'verify_installation') { throw [UnauthorizedAccessException]::new('private pointer') }
    @{path=$exe;sha256=$sha;version=$version;bridge_sha256=('a'*64)} | ConvertTo-Json -Compress
}
function Invoke-AASharpProcess {
    $observed.Add($stage)
    if ($stage -eq $blocked) { throw [ComponentModel.Win32Exception]::new(5,'private command') }
    if ($stage -eq 'setup' -and $blocked -eq 'invalid') { return [pscustomobject]@{Output='invalid';ExitCode=1} }
    if ($stage -eq 'setup' -and $blocked -eq 'queued') { return [pscustomobject]@{Running=$true} }
    if ($stage -eq 'setup' -and $blocked -eq 'answered') {
        return [pscustomobject]@{Running=$false;Output='{"ok":true,"code":"PREPARING","installed":true,"next_action":"check_status"}';ExitCode=0}
    }
    $outcome = switch ($stage) {
        verify { @{fixture=$false;ok=$true;version=$version;architecture=$arch;runtime='dotnet-single-file';bridge_sha256=('a'*64)} }
        install { @{ok=$false;code='VERSION_CONFLICT';version_relation='newer'} }
        upgrade { @{ok=$true;skills=@{updated=1;preserved=1;path='private folder'}} }
        setup { @{ok=$false;code='PERMISSION_DENIED';message='private response';retryable=$true} }
        default { throw 'Unexpected extra request' }
    }
    [pscustomobject]@{Output=($outcome | ConvertTo-Json -Compress);ExitCode=0}
}
'@
$entry = [regex]::Matches($parsed.Extent.Text,'(?m)^try \{\r?\n    if \(\$PSVersionTable')
if ($entry.Count -ne 1) { throw 'Expected a single installation entry point.' }
$isolated = [scriptblock]::Create($parsed.Extent.Text.Insert($entry[0].Index,$stub + [Environment]::NewLine))
foreach ($blocked in 'verify','install','upgrade','verify_installation','setup','status') {
    $observed = [Collections.Generic.List[string]]::new()
    $raw = if ($blocked -eq 'status') { & $isolated -Status -Json } else { & $isolated -InstallOnly -Json }
    $receipt = $raw | ConvertFrom-Json
    $expected = switch ($blocked) {
        verify { 'verify' }
        install { 'verify,install' }
        status { 'status' }
        setup { 'verify,install,upgrade,setup' }
        default { 'verify,install,upgrade' }
    }
    if (($observed -join ',') -ne $expected -or $raw -match 'private' -or
        $receipt.ok -or $receipt.ready -or $receipt.code -ne 'PERMISSION_DENIED' -or
        $receipt.next_action -ne 'review_host_policy' -or !$receipt.requires_user -or
        $receipt.retryable -ne $false -or $receipt.stage -ne $blocked) { throw "Denied $blocked was replayed or misreported." }
    if ($blocked -in 'setup','status') {
        if (!$receipt.installed) { throw 'Forgot the verified installation.' }
    } elseif ($null -ne $receipt.installed) { throw 'Unverified installation must be unknown.' }
    if ($blocked -in 'verify_installation','setup') {
        if ($receipt.skill_sync.updated -ne 1 -or $receipt.skill_sync.preserved -ne 1) { throw 'Lost guide results.' }
    } elseif ($receipt.skill_sync) { throw 'Unexpected guide update.' }
    if (($blocked -eq 'verify_installation') -ne ($null -eq $receipt.win32_error)) { throw 'Guessed a system error.' }
}
foreach ($blocked in 'legacy','invalid') {
    $observed.Clear()
    $raw = & $isolated -InstallOnly -Json
    $receipt = $raw | ConvertFrom-Json
    $expected = if ($blocked -eq 'legacy') { 'PERMISSION_DENIED' } else { 'RECEIPT_UNKNOWN' }
    if (($observed -join ',') -ne 'verify,install,upgrade,setup' -or $receipt.code -ne $expected -or
        $raw -match 'private' -or !$receipt.installed -or $receipt.retryable -or $receipt.skill_sync.updated -ne 1) {
        throw 'The native result was replayed, leaked data, or lost installation evidence.'
    }
}
foreach ($blocked in 'legacy','invalid','queued','answered','setup') {
    $observed.Clear()
    $raw = & $isolated -Start -Json
    $receipt = $raw | ConvertFrom-Json
    $expected = switch ($blocked) {
        'invalid' { 'RECEIPT_UNKNOWN' }
        'queued' { 'PREPARING' }
        'answered' { 'PREPARING' }
        default { 'PERMISSION_DENIED' }
    }
    if (($observed -join ',') -ne 'verify,install,upgrade,setup' -or $receipt.code -ne $expected -or
        $raw -match 'private' -or !$receipt.installed -or $receipt.retryable -or $receipt.skill_sync.updated -ne 1) {
        throw 'A queue acknowledgement was lost or replaced by an unsolicited status request.'
    }
}
Write-Output 'Queue and access results preserved installation and guide evidence without replay or private data.'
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
