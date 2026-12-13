#Requires -Version 7.0
# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
# Dot-source from the isolated WPF tests after selecting the fixture.
function Invoke-FixtureCli {
    $result = & $exe @args | ConvertFrom-Json
    if ($LASTEXITCODE -or !$result.ok) { throw "Fixture CLI returned $($result.code) during $($args[0])." }
    return $result
}
# A real harness keeps one MCP client connected across checks. Polling by
# repeatedly launching the installed EXE can swamp cold-start measurements.
function Invoke-FixtureRpc([string] $Method, [hashtable] $Payload, [switch] $Notify) {
    $message = @{jsonrpc='2.0';method=$Method;params=$Payload}
    if (!$Notify) { $message.id = ++$script:rpcId }
    $script:client.StandardInput.WriteLine(($message | ConvertTo-Json -Compress -Depth 10))
    $script:client.StandardInput.Flush()
    if ($Notify) { return }
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $read = $script:client.StandardOutput.ReadLineAsync()
        $remaining = 30000 - [int]$timer.ElapsedMilliseconds
        if ($remaining -le 0 -or !$read.Wait($remaining)) { throw "MCP timeout on $Method" }
        if (!$read.Result) { throw "MCP client exited during $Method" }
        $reply = $read.Result | ConvertFrom-Json
    } while ($null -eq $reply.id)
    if ($reply.id -ne $message.id -or $reply.error) { throw "Bad MCP response to $Method" }
    return $reply.result
}
function Start-FixtureClient {
    $script:rpcId = 0
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.ArgumentList.Add('mcp')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $script:client = [Diagnostics.Process]::Start($start)
    $script:clientErrors = $script:client.StandardError.ReadToEndAsync()
    $hello = Invoke-FixtureRpc initialize @{protocolVersion='2025-11-25';capabilities=@{};clientInfo=@{name='AA# WPF test';version='1'}}
    if ($hello.protocolVersion -ne '2025-11-25') { throw 'MCP handshake failed.' }
    Invoke-FixtureRpc notifications/initialized @{} -Notify
}
function Invoke-FixtureTool([string] $Name, [hashtable] $Payload=@{}) {
    $result = (Invoke-FixtureRpc tools/call @{name=$Name;arguments=$Payload}).structuredContent
    if (!$result -or (!$result.ok -and $Name -ne 'maa_desktop_status')) { throw "$Name failed with $($result.code)" }
    return $result
}
function Close-FixtureClient {
    if (!$script:client) { return }
    try {
        $script:client.StandardInput.Close()
        if (!$script:client.WaitForExit(10000) -or $script:client.ExitCode -or
            !$script:clientErrors.Wait(2000) -or $script:clientErrors.Result) { throw 'MCP did not exit cleanly.' }
    } finally { $script:client.Dispose(); $script:client = $null }
}
function Stop-FixtureHost {
    $status = Invoke-FixtureTool maa_desktop_status
    if (!$status.ok) { return }
    $target = Get-Process -Id $status.pid
    if ($target.Path -ne $maa) { throw 'Refusing to close a different host.' }
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    while ((Invoke-FixtureTool maa_updates).resource_update.state -in 'checking','updating','loading','pending') {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Resource update is still active.' }
        Start-Sleep -Seconds 1
    }
    $null = Invoke-FixtureTool maa_shutdown @{pid=$target.Id}
    if (!$target.WaitForExit(15000)) { throw 'Test MAA did not exit.' }
}
