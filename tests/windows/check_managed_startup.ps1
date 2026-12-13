#Requires -Version 7.0
# SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
# Interactive WPF smoke test using an isolated fixture and the full official Windows ZIP.
# Does not connect to an emulator, modify scheduled tasks or accept a user agreement.
param(
    [Parameter(Mandatory)][string] $FixtureExe,
    [Parameter(Mandatory)][string] $MaaZip,
    [string] $PreviousFixture,
    [switch] $CheckResourceUpdate,
    [switch] $CheckCurrentResources,
    [switch] $CheckLabelExpiry,
    [string] $TestDir = (Join-Path ([IO.Path]::GetTempPath()) ('AA# WPF ' + [Guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
if ($CheckCurrentResources -and $CheckResourceUpdate) { throw 'Choose either an up-to-date package or a pending resource update.' }
if ($env:DOTNET_STARTUP_HOOKS) { throw 'Use a clean shell without global startup hooks.' }
$FixtureExe = (Get-Item -LiteralPath $FixtureExe).FullName
$MaaZip = (Get-Item -LiteralPath $MaaZip).FullName
$TestDir = [IO.Path]::GetFullPath($TestDir)
if (Test-Path -LiteralPath $TestDir) { throw 'TestDir must be new.' }
$root = Join-Path $TestDir 'Programs/AASharp'
$maa = Join-Path $root 'MAA/MAA.exe'
$gui = Join-Path $root 'MAA/config/gui.new.json'
$oldDir = $env:MAA_BRIDGE_DIR
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$element = [System.Windows.Automation.AutomationElement]
$desc = [System.Windows.Automation.TreeScope]::Descendants
$toggle = [System.Windows.Automation.TogglePattern]::Pattern

function Invoke-FixtureCli {
    $result = & $exe @args | ConvertFrom-Json
    if ($LASTEXITCODE -or !$result.ok) { throw ($result | ConvertTo-Json -Depth 5) }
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
    while ((Invoke-FixtureTool maa_updates).resource_update.state -in 'updating','loading','pending') {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Resource update is still active.' }
        Start-Sleep -Seconds 1
    }
    $null = Invoke-FixtureTool maa_shutdown @{pid=$target.Id}
    if (!$target.WaitForExit(15000)) { throw 'Test MAA did not exit.' }
}
function Assert-ResourceUpdate([switch] $AfterRestart) {
    # Keep the already-current and actual-download cases distinct. A failed
    # network request must not turn into a successful "no update" observation.
    $zip = [IO.Compression.ZipFile]::OpenRead($MaaZip)
    try {
        $reader = [IO.StreamReader]::new($zip.GetEntry('resource/version.json').Open())
        try { $baseline = ($reader.ReadToEnd() | ConvertFrom-Json).last_updated } finally { $reader.Dispose() }
    } finally { $zip.Dispose() }
    $deadline = [DateTime]::UtcNow.AddMinutes(3)
    $settled = $null
    do {
        $live = (Invoke-FixtureTool maa_updates).resource_update
        $log = Get-Content -LiteralPath (Join-Path $root 'MAA/debug/gui.log')
        $start = ($log | Select-String 'MaaAssistantArknights GUI started' | Select-Object -Last 1).LineNumber
        $recent = $log | Select-Object -Skip $start
        $checks = ($recent | Select-String '/api/resources/MaaResource/latest').Count
        $downloads = ($recent | Select-String 'Start to download file.*MaaResourceGithub.zip').Count
        if ($CheckCurrentResources) {
            if ($downloads -gt 0 -or $live.state -eq 'applied') { throw 'Package is no longer current. Run the download case.' }
            if ($checks -eq 1 -and ($recent | Select-String 'HTTP: OK GET .*/api/resources/MaaResource/latest') -and
                $live.state -eq 'watching') {
                if (!$settled) { $settled = [DateTime]::UtcNow.AddSeconds(5) }
                if ([DateTime]::UtcNow -ge $settled) { break }
            } else { $settled = $null }
        } elseif ($AfterRestart -and $checks -ge 1 -and $live.state -eq 'watching') { break }
        elseif (!$AfterRestart -and $live.state -eq 'applied') { break }
        if ([DateTime]::UtcNow -gt $deadline) { throw "Pending live update from $baseline. State $($live.state)." }
        Start-Sleep -Seconds 2
    } while ($true)
    $disk = (Get-Content -LiteralPath (Join-Path $root 'MAA/resource/version.json') -Raw | ConvertFrom-Json).last_updated
    # ConvertFrom-Json already materializes an ISO timestamp as a UTC DateTime.
    $utc = ([DateTimeOffset]$live.version_utc).UtcDateTime.ToString('yyyy-MM-dd HH:mm:ss.fff')
    $expectedVersion = if ($CheckCurrentResources) { $disk -eq $baseline } else { $disk -gt $baseline }
    if ($live.enabled -ne $true -or $live.source -ne 'GitHub' -or $utc -ne $disk -or !$expectedVersion -or $checks -ne 1) {
        throw "Update did not match the running host. Start $baseline, disk $disk, running $utc, checks $checks."
    }
    if ($AfterRestart -or $CheckCurrentResources) {
        if ($downloads -ne 0) { throw 'Unexpected duplicate resource download.' }
    } elseif ($downloads -ne 1 -or $live.download_source -ne 'GitHub') { throw 'Unexpected download or channel.' }
    Write-Host "Resources $baseline -> $utc UTC. Checks $checks, downloads $downloads, state $($live.state)."
}
function Assert-MirrorNotice {
    # The caller just stopped a fresh, credential-free MAA under TestDir.
    if (!(Invoke-FixtureCli --bundle-info).fixture -or (Get-Process -Name MAA -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $maa })) { throw 'Expected a stopped fixture.' }
    $file = Get-Item -LiteralPath $gui
    if ($file.LinkType -or !$file.FullName.StartsWith($TestDir+'\',[StringComparison]::OrdinalIgnoreCase)) {
        throw 'Unexpected fixture settings path.'
    }
    $settings = [IO.File]::ReadAllText($gui)
    if (($settings | ConvertFrom-Json).Update.UpdateSource -ne 'GitHub') { throw 'Expected the default source.' }
    $settings = $settings -replace '"UpdateSource":\s*"GitHub"','"UpdateSource": "MirrorChyan"'
    $settings = $settings -replace '"MinimizeOnStartup":\s*false','"MinimizeOnStartup": true'
    $settings = $settings -replace '"MinimizeToTray":\s*false','"MinimizeToTray": true'
    [IO.File]::WriteAllText($gui,$settings,[Text.UTF8Encoding]::new($false))
    $null = Start-FixtureHost $true
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        $live = (Invoke-FixtureTool maa_updates).resource_update
        $log = Get-Content -LiteralPath (Join-Path $root 'MAA/debug/gui.log')
        $start = ($log | Select-String 'MaaAssistantArknights GUI started' | Select-Object -Last 1).LineNumber
        $recent = $log | Select-Object -Skip $start
        if ($recent | Select-String 'MessageBox #\d+ shown') { throw 'Unexpected dialog during the startup check.' }
        if ($live.program_notice -eq 'mirror_requires_cdk' -and $live.source -eq 'MirrorChyan' -and
            ($recent | Select-String '/api/resources/MAA/latest').Count -eq 1 -and
            ($recent | Select-String '/api/resources/MaaResource/latest').Count -eq 1) {
            if ((Get-Content -LiteralPath $gui -Raw | ConvertFrom-Json).Update.UpdateSource -ne 'MirrorChyan') {
                throw 'Saved update source changed.'
            }
            Write-Host 'No CDK dialog. Native program and resource checks ran once each with MirrorChyan still selected.'
            return
        }
        Start-Sleep -Milliseconds 500
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'MAA startup is still blocked by the MirrorChyan warning.'
}
function Start-FixtureHost([bool] $Wake,[switch] $ControlOff) {
    $options = @{FilePath=$maa; WorkingDirectory=(Split-Path -LiteralPath $maa); PassThru=$true; WindowStyle='Hidden'}
    if ($Wake) { $options.ArgumentList = @('--skip-startup-auto-run','--keep-awake','10') }
    $proc = Start-Process @options
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        if ($proc.HasExited) { throw 'MAA exited before loading AA#.' }
        $status = Invoke-FixtureTool maa_desktop_status
        if ($status.tab_ready -and $status.pid -eq $proc.Id) { break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$status.auto_load -or !$status.private_maa -or !$status.tab_ready -or $proc.Id -ne $status.pid) { throw 'AA# did not load.' }
    if ($ControlOff) {
        if ($status.authorized -ne $false) { throw 'A restarted MAA lost the disabled control setting.' }
        return $proc.Id
    }
    $plan = Invoke-FixtureTool maa_schedule
    if ($plan.recent.tracking -ne 'available' -or $plan.recent.runs.Count -ne 0) {
        throw 'The official host did not expose the timer observer, or mere startup was counted as a real run.'
    }
    if ($plan.skip_startup_run -ne $Wake -or $plan.busy -or $plan.run_on_startup -or $plan.enabled_count -ne 0) {
        throw 'Unexpected startup or schedule state.'
    }
    return $proc.Id
}
function Get-FixtureWindows([int] $ProcessId) {
    $filter = [System.Windows.Automation.PropertyCondition]::new($element::ProcessIdProperty, $ProcessId)
    $element::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$filter)
}
function Find-FixtureControl([int] $ProcessId,[string] $Id,[int] $Seconds=20) {
    $condition = [System.Windows.Automation.PropertyCondition]::new($element::AutomationIdProperty,$Id)
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        foreach ($window in Get-FixtureWindows $ProcessId) {
            try {
                $found = $window.FindFirst($desc,$condition)
                if ($found) { return $found }
            } catch [System.Windows.Automation.ElementNotAvailableException] {}
        }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($Seconds -gt 0) { throw "Missing $Id. Check the official announcement feed and the WPF fixture." }
}
function Open-FixtureTab([int] $hostId) {
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $label = [System.Windows.Automation.PropertyCondition]::new($element::NameProperty,'AA#')
    foreach ($window in Get-FixtureWindows $hostId) {
        $item = $window.FindFirst($desc,$label)
        if (!$item) { continue }
        if ($item.Current.ClassName -ne 'TabItem') { $item = $walker.GetParent($item) }
        if ($item.Current.ClassName -eq 'TabItem') {
            $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
            break
        }
    }
    $setting = Find-FixtureControl $hostId HideAnnouncements
    if ($setting.GetCurrentPattern($toggle).Current.ToggleState -ne 'On') { throw 'Tab and dialog disagree.' }
}
function Assert-FixtureMcpPage([int] $ProcessId,[bool] $Enabled) {
    $button = Find-FixtureControl $ProcessId CheckMcp
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $result = Find-FixtureControl $ProcessId McpResult
    $deadline = [datetime]::UtcNow.AddSeconds(22)
    do {
        $text = $result.Current.Name
        if ($button.Current.IsEnabled -and $text -and $text -notmatch '正在核对') { break }
        Start-Sleep -Milliseconds 120
    } while ([datetime]::UtcNow -lt $deadline)
    if (!$button.Current.IsEnabled -or $text -notmatch '已核对 \d+ 个工具' -or
        ($Enabled -and $text -notmatch '本机已连通 MAA') -or (!$Enabled -and $text -notmatch '控制已关闭')) {
        throw "Unexpected local connection summary on AA# tab. $text"
    }
    $copy = Find-FixtureControl $ProcessId CopyMcpTest 0
    if (($null -ne $copy -and !$copy.Current.IsOffscreen) -ne $Enabled) {
        throw 'Assistant verification must only appear for a connected, authorized host.'
    }
    if ((Invoke-FixtureTool maa_desktop_status).connection_label) { throw 'Unexpected label before copy.' }
    if ($Enabled) {
        $previous = ''
        foreach ($attempt in 1,2) {
            # AASharpFixture captures the prompt in memory, never in the real clipboard.
            $copy.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $deadline = [datetime]::UtcNow.AddSeconds(6)
            do {
                Start-Sleep -Milliseconds 100
                $match = [regex]::Match($result.Current.Name,'[A-Z2-9]{3}-[A-Z2-9]{3}')
                if ($match.Success -and $match.Value -cne $previous) { break }
            } while ([datetime]::UtcNow -lt $deadline)
            $reply = Invoke-FixtureTool maa_desktop_status
            if (!$match.Success -or $match.Value -ceq $previous -or $match.Value -cne $reply.connection_label) {
                throw 'The MCP client and the current AA# tab did not see the same fresh label.'
            }
            $previous = $match.Value
        }
        if ($CheckLabelExpiry) {
            # Use the real monotonic timeout. Do not adjust the machine clock.
            Start-Sleep -Seconds 121
            if ((Invoke-FixtureTool maa_desktop_status).connection_label) { throw 'A two-minute label outlived its lifetime.' }
            $expiryDeadline = [datetime]::UtcNow.AddSeconds(8)
            while ($result.Current.Name -notmatch '标记已过期' -and [datetime]::UtcNow -lt $expiryDeadline) {
                Start-Sleep -Milliseconds 200
            }
            if ($result.Current.Name -notmatch '标记已过期' -or $result.Current.Name.Contains($previous)) {
                throw 'Expired label stayed visible in MAA.'
            }
            $copy.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
            $renewalDeadline = [datetime]::UtcNow.AddSeconds(5)
            while ($result.Current.Name -notmatch '[A-Z2-9]{3}-[A-Z2-9]{3}' -and [datetime]::UtcNow -lt $renewalDeadline) {
                Start-Sleep -Milliseconds 120
            }
            $fresh = Invoke-FixtureTool maa_desktop_status
            if (!$fresh.connection_label -or $fresh.connection_label -eq $previous -or
                !$result.Current.Name.Contains($fresh.connection_label)) { throw 'Could not renew a label.' }
            Write-Output 'Both the tab and independent MCP client expired the label after two minutes and accepted a new one.'
        }
    }
}
function Assert-FixtureControlAccess([int] $ProcessId) {
    $PSNativeCommandUseErrorActionPreference = $false
    $access = (Find-FixtureControl $ProcessId Access).GetCurrentPattern($toggle)
    if ($access.Current.ToggleState -ne 'On') { throw 'Expected permission in the isolated fixture.' }
    Assert-FixtureMcpPage $ProcessId $true
    try {
        $access.Toggle()
        if ((Invoke-FixtureTool maa_desktop_status).connection_label) { throw 'Disabling control must clear the label.' }
        Assert-FixtureMcpPage $ProcessId $false
        $off = & $exe --json mcp --check | ConvertFrom-Json
        if ($LASTEXITCODE -ne 1 -or $off.ok -or $off.code -ne 'MCP_DISABLED' -or !$off.transport_verified -or
            !$off.desktop_online -or $off.mcp_allowed -ne $false -or $access.Current.ToggleState -ne 'Off') {
            throw "Disabled access mismatch. Exit $LASTEXITCODE, $($off.code), switch $($access.Current.ToggleState)."
        }
        $script:offSetting = [IO.File]::ReadAllText((Join-Path $TestDir 'mcp-access.json'))
        if (($script:offSetting | ConvertFrom-Json).enabled -ne $false) { throw 'Off setting was not saved.' }
    } finally {
        if ($access.Current.ToggleState -eq 'Off') { $access.Toggle() }
    }
    if (!(Invoke-FixtureTool maa_desktop_status).authorized) { throw 'Fixture access not restored.' }
    Write-Output 'Local MCP verified both tool lists against MAA. Disabled control stayed off during the check.'
    Write-Output 'AA# tab and independent MCP client matched two distinct labels. Disabled control cleared the label.'
}
function Open-ProfilePicker([int] $ProcessId) {
    $scope=Find-FixtureControl $ProcessId PreviewScope
    $combo=$scope.GetCurrentPattern([Windows.Automation.ExpandCollapsePattern]::Pattern)
    $combo.Expand()
    # Searching every window may resolve the popup's visual wrapper, which
    # exposes the same AutomationId without the selection pattern.
    $container=$scope.GetCurrentPattern([Windows.Automation.ItemContainerPattern]::Pattern)
    $entry=$container.FindItemByProperty($null,$element::NameProperty,'按顺序选配置')
    if (!$entry -or $entry.Current.AutomationId -ne 'PickProfiles') { throw 'Missing profile option.' }
    $entry.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
    if ($combo.Current.ExpandCollapseState -ne 'Collapsed') { $combo.Collapse() }
}
function Assert-ProfilePicker([int] $ProcessId) {
    $profiles=Invoke-FixtureTool maa_profiles
    if ($profiles.profiles.Count -ne 1 -or $profiles.profiles[0].account_configured) {
        throw 'This test requires an untouched single MAA profile without a configured account.'
    }
    $invoke=[System.Windows.Automation.InvokePattern]::Pattern
    Open-ProfilePicker $ProcessId
    $preview=Find-FixtureControl $ProcessId Preview
    $clear=Find-FixtureControl $ProcessId ClearProfiles
    $choiceId='ProfileChoice-'+$profiles.current
    $choice=Find-FixtureControl $ProcessId $choiceId 8
    if ($preview.Current.IsEnabled -or $clear.Current.IsEnabled -or $choice.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') {
        throw 'Choosing the picker should not select a profile.'
    }
    $choice.GetCurrentPattern($toggle).Toggle()
    $deadline=[datetime]::UtcNow.AddSeconds(5)
    while (!$preview.Current.IsEnabled -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (!$preview.Current.IsEnabled -or $choice.Current.Name -cne ('1 · '+$profiles.current)) { throw 'Missing profile position.' }
    $preview.GetCurrentPattern($invoke).Invoke()
    $text=Find-FixtureControl $ProcessId PreviewResult
    $deadline=[datetime]::UtcNow.AddSeconds(20)
    while ($text.Current.Name -notmatch '本批暂不能运行' -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if (!$text.Current.Name.Contains($profiles.current) -or $text.Current.Name -notmatch '本批暂不能运行') {
        throw "The unconfigured profile should report a conflict. $($text.Current.Name)"
    }
    $start=Find-FixtureControl $ProcessId StartProtected 0
    if ($start -and $start.Current.IsEnabled) { throw 'A blocked profile must not enable a start button.' }
    $clear.GetCurrentPattern($invoke).Invoke()
    $deadline=[datetime]::UtcNow.AddSeconds(5)
    while ($preview.Current.IsEnabled -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if ($preview.Current.IsEnabled -or $clear.Current.IsEnabled) { throw 'Clearing the list left an active selection.' }
    $choice.GetCurrentPattern($toggle).Toggle()
    (Find-FixtureControl $ProcessId ReloadProfiles).GetCurrentPattern($invoke).Invoke()
    $deadline=[datetime]::UtcNow.AddSeconds(5)
    while ($preview.Current.IsEnabled -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
    if ($preview.Current.IsEnabled -or (Find-FixtureControl $ProcessId $choiceId).GetCurrentPattern($toggle).Current.ToggleState -ne 'Off' -or
        (Test-Path -LiteralPath (Join-Path $TestDir 'workflow.json'))) { throw 'Reload must clear the list without starting a job.' }
    Write-Output 'Official profile picker: empty default, numbering, blocked preview, clear and reload passed.'
}
function Assert-FixtureProfileOrder {
    # Only the new, isolated fixture can be edited. Keep Default active, and
    # restore its original document before the next startup test.
    $expected=Join-Path $TestDir 'Programs/AASharp/MAA/config/gui.new.json'
    if ($gui -ne $expected -or !(Invoke-FixtureCli --bundle-info).fixture -or
        (Get-Process MAA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $maa }) -or
        (Test-Path -LiteralPath (Join-Path $TestDir 'workflow.json'))) { throw 'Expected the stopped private test instance.' }
    $original=[IO.File]::ReadAllBytes($gui)
    $document=[IO.File]::ReadAllText($gui)
    $config=$document | ConvertFrom-Json -AsHashtable -Depth 100
    if ($config.Configurations.Count -ne 1 -or $config.Current -ne 'Default') { throw 'Unexpected fixture profiles.' }
    $order=@('Fixture B','Fixture A')
    foreach ($suffix in 'A','B') {
        $copy=($document | ConvertFrom-Json -AsHashtable -Depth 100).Configurations.Default
        $copy.Gui.ConnectSettings.AutoDetect=$false
        $copy.Gui.ConnectSettings.AlwaysAutoDetect=$false
        $copy.Gui.ConnectSettings.Address='127.0.0.1:1'
        $copy.Gui.RuntimeSettings.ClientType='Official'
        foreach ($task in $copy.TaskQueue) {
            $task.IsEnable=$task.TaskType -in 'StartUp','Award'
            if ($task.TaskType -eq 'StartUp') {
                $task.AccountSwitchEnabled=$true
                $task.AccountName=if ($suffix -eq 'A') { '123****1001' } else { '123****1002' }
            }
            if ($task.TaskType -eq 'Award') { $task.FreeGacha=$false }
        }
        $config.Configurations["Fixture $suffix"]=$copy
    }
    try {
        [IO.File]::WriteAllText($gui,($config | ConvertTo-Json -Depth 100),[Text.UTF8Encoding]::new($false))
        $hostId=Start-FixtureHost $false
        Open-FixtureTab $hostId
        Open-ProfilePicker $hostId
        $preview=Find-FixtureControl $hostId Preview
        $protected=Find-FixtureControl $hostId PreviewProtected
        if ($preview.Current.IsEnabled -or $protected.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') {
            throw 'A fresh profile picker must not be armed.'
        }
        foreach ($name in $order) { (Find-FixtureControl $hostId "ProfileChoice-$name").GetCurrentPattern($toggle).Toggle() }
        $protected.GetCurrentPattern($toggle).Toggle()
        $preview.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        $text=Find-FixtureControl $hostId PreviewResult
        $deadline=[datetime]::UtcNow.AddSeconds(20)
        while (!$text.Current.Name -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 150 }
        $body=$text.Current.Name
        if ($body -notmatch '1\. Fixture B' -or $body -notmatch '2\. Fixture A' -or $body -match '本批暂不能运行|123\*') {
            throw "Unexpected profile preview. $body"
        }
        if ([regex]::Matches($body,'游戏日 \d{4}-\d{2}-\d{2}').Count -ne 1 -or
            !$body.Contains('按 Official 计时') -or !$body.Contains('下次刷新')) {
            throw 'A shared clock should appear exactly once for two profiles on the same client.'
        }
        $confirm=Find-FixtureControl $hostId ConfirmProtected
        $start=Find-FixtureControl $hostId StartProtected
        if ($start.Current.IsEnabled -or $start.Current.Name -notmatch '所选 2 份配置') { throw 'Missing explicit confirmation.' }
        $confirm.GetCurrentPattern($toggle).Toggle()
        $deadline=[datetime]::UtcNow.AddSeconds(5)
        while (!$start.Current.IsEnabled -and [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if (!$start.Current.IsEnabled) { throw 'Confirmation did not enable the selected profile action.' }
        # Invalidate by changing the order. Never invoke the start button.
        $choice=Find-FixtureControl $hostId 'ProfileChoice-Fixture B'
        $choice.GetCurrentPattern($toggle).Toggle()
        $choice.GetCurrentPattern($toggle).Toggle()
        $count=Find-FixtureControl $hostId ProfileCount
        $deadline=[datetime]::UtcNow.AddSeconds(5)
        while ($count.Current.Name -notmatch 'Fixture A → Fixture B' -and [datetime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 100
        }
        $after=Find-FixtureControl $hostId StartProtected 0
        if ($after -and $after.Current.IsEnabled) { throw 'Reordering left an active start button.' }
        if (Test-Path -LiteralPath (Join-Path $TestDir 'workflow.json')) { throw 'Unexpected workflow after reordering.' }
        if ((Invoke-FixtureTool maa_profiles).current -ne 'Default') { throw 'Preview switched the active profile.' }
        if ($choice.Current.Name -ne '2 · Fixture B') { throw "Wrong row number. $($choice.Current.Name)" }
        if ($count.Current.Name -notmatch 'Fixture A → Fixture B') { throw "Wrong order summary. $($count.Current.Name)" }
        Write-Output 'Two synthetic profiles in official MAA: reverse order, confirmation and invalidation passed. No task started.'
    } finally {
        try {
            if (Get-Process MAA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $maa }) { Stop-FixtureHost }
        } finally {
            if (!(Get-Process MAA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $maa })) {
                [IO.File]::WriteAllBytes($gui,$original)
            }
        }
    }
}
function Assert-RecentReceipts([int] $ProcessId,$Result,[long] $At) {
    # Pair a completed synthetic timer with the test AA# receipt. Never enable
    # a real timer or write any queue request.
    $store=Join-Path $TestDir 'timer-history-v1.json'
    if ((Get-Process -Id $ProcessId).Path -ne $maa -or $TestDir -ne $env:MAA_BRIDGE_DIR -or
        !(Invoke-FixtureCli --bundle-info).fixture -or (Test-Path -LiteralPath $store)) {
        throw 'Expected the isolated test host without any previous timers.'
    }
    # Place the timer around the most recent 04:00 on the fixture's official
    # server, independently of the Windows time zone. Never set a future end.
    $zone=[TimeSpan]::FromHours(8)
    $server=[DateTimeOffset]::FromUnixTimeSeconds($At).ToOffset($zone)
    $opening=[DateTimeOffset]::new($server.Date.AddHours(4),$zone)
    if ($opening -gt $server) { $opening=$opening.AddDays(-1) }
    $ending=[Math]::Min($At*1000,$opening.AddMinutes(5).ToUnixTimeMilliseconds())
    $entry=@{
        Id=[guid]::NewGuid().ToString('N'); Start=$opening.AddMinutes(-5).ToUnixTimeMilliseconds(); End=$ending; Result='completed'
        ProfileKey=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData(
            [Text.Encoding]::UTF8.GetBytes('Default'))).ToLowerInvariant()
        Tasks=@('Fight')
    }
    $saved=@{schema=1;runs=@($entry)} | ConvertTo-Json -Compress -Depth 8
    $bytes=[Text.Encoding]::UTF8.GetBytes($saved)
    $toggle=Find-FixtureControl $ProcessId TodayRange
    $invoke=[System.Windows.Automation.InvokePattern]::Pattern
    $handle=[IO.File]::Open($store,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        try { $handle.Write($bytes,0,$bytes.Length) }
        finally { $handle.Dispose() }
        $toggle.GetCurrentPattern($invoke).Invoke()
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while ($Result.Current.Name -notmatch '已确认 2 份队列' -and [datetime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 150
        }
        $reported=Invoke-FixtureTool maa_status @{view='recent'}
        if ($Result.Current.Name -notmatch '近 24 小时' -or !$Result.Current.Name.Contains('MAA 定时 · Default · 作战') -or
            !$Result.Current.Name.Contains('AA# · 当时的当前账号 · 领奖') -or $reported.confirmed -ne 2 -or
            $reported.aa_confirmed -ne 1 -or $reported.timer_confirmed -ne 1 -or
            $reported.items[0].source -ne 'aa_workflow' -or $reported.items[1].source -ne 'maa_native_timer' -or
            $reported.items[1].profile -ne 'Default') {
            throw "The WPF and MCP cross-source histories did not match. $($Result.Current.Name)"
        }
        $toggle.GetCurrentPattern($invoke).Invoke()
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while ($Result.Current.Name -notmatch '已确认 1 份队列' -and [datetime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 150
        }
        if ($Result.Current.Name -notmatch '已确认 1 份队列' -or $Result.Current.Name.Contains('作战')) {
            throw 'Switching back to the local day left a timer in the AA# list.'
        }
        $game=Find-FixtureControl $ProcessId TodayGame
        $game.GetCurrentPattern($invoke).Invoke()
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while ($Result.Current.Name -notmatch '游戏日 \d{4}-\d{2}-\d{2}' -and [datetime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 100
        }
        $report=Invoke-FixtureTool maa_status @{view='game_day'}
        $from=[DateTimeOffset]::Parse($report.since)
        $reset=[DateTimeOffset]::Parse($report.next_reset_at)
        $expectedAA=[int]([DateTimeOffset]::FromUnixTimeSeconds($At) -ge $from)
        $expectedTimer=[int]([DateTimeOffset]::FromUnixTimeMilliseconds($ending) -ge $from)
        $count=$expectedAA+$expectedTimer
        $summary=$Result.Current.Name
        if (!$report.ok -or $report.view -ne 'game_day' -or $report.client_source -ne 'active_profile' -or
            $report.reference_client -ne 'Official' -or $report.server_offset -ne '+08:00' -or
            $reset-$from -ne [TimeSpan]::FromDays(1) -or $from.ToOffset([TimeSpan]::FromHours(8)).TimeOfDay -ne [TimeSpan]::FromHours(4) -or
            !$summary.Contains("游戏日 $($report.game_date)") -or !$summary.Contains('Official') -or
            !$summary.Contains("已确认 $count 份队列") -or !$summary.Contains($reset.ToString('MM-dd HH:mm')) -or
            $summary.Contains('MAA 定时 · Default · 作战') -ne [bool]$expectedTimer -or
            $summary.Contains('AA# · 当时的当前账号 · 领奖') -ne [bool]$expectedAA -or
            $report.aa_confirmed -ne $expectedAA -or $report.timer_confirmed -ne $expectedTimer) {
            throw "Server day, next reset or receipt count disagrees between WPF and MCP. $summary"
        }
        $terminal=Invoke-FixtureCli status --game-day Official --json
        if ($terminal.client_source -ne 'explicit' -or $terminal.confirmed -ne $report.confirmed -or
            $terminal.reference_client -ne $report.reference_client -or $terminal.game_date -ne $report.game_date -or
            $terminal.timer_reset_crossings -ne $expectedTimer -or $report.timer_reset_crossings -ne $expectedTimer -or
            $summary.Contains('（跨刷新）') -ne [bool]$expectedTimer) {
            throw 'WPF, CLI and MCP disagreed about a timer spanning the server reset.'
        }
        if ($expectedTimer) {
            foreach ($payload in $report,$terminal) {
                $observed=@($payload.items | Where-Object { $_.source -eq 'maa_native_timer' })
                if ($observed.Count -ne 1 -or !$observed[0].crossed_reset -or
                    ([DateTimeOffset]$observed[0].started_at).ToUnixTimeMilliseconds() -ne $entry.Start -or
                    ([DateTimeOffset]$observed[0].confirmed_at).ToUnixTimeMilliseconds() -ne $ending) {
                    throw 'The timer no longer has the exact synthetic start and finish.'
                }
            }
        }
        Write-Output 'WPF, CLI and MCP agreed on the crossing marker and exact timer evidence.'
        $game.GetCurrentPattern($invoke).Invoke()
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while (($Result.Current.Name.Contains('游戏日') -or !$Result.Current.Name.Contains('AA# 已确认 1 份队列')) -and
            [datetime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if ($Result.Current.Name.Contains('游戏日') -or !$Result.Current.Name.Contains('AA# 已确认 1 份队列')) {
            throw 'The receipt panel did not return to the local calendar day.'
        }
        Write-Output 'WPF and MCP agreed on the active server clock, next reset and both receipt counts.'
    } finally {
        if ([IO.File]::ReadAllText($store) -cne $saved) { throw 'Unexpected timer edit. Preserving the record.' }
        [IO.File]::Delete($store)
    }
    Write-Output 'WPF and MCP matched two simulated sources, then switched back to AA# only.'
}
function Assert-ReceiptRefresh([int] $ProcessId,$Result) {
    # Simulate the appearance of a completed receipt in the private test
    # mailbox. This contains no command, pending submission or live worker.
    $file=Join-Path $TestDir 'workflow.json'
    if ((Get-Process -Id $ProcessId).Path -ne $maa -or $TestDir -ne $env:MAA_BRIDGE_DIR -or
        !(Invoke-FixtureCli --bundle-info).fixture -or (Test-Path -LiteralPath $file)) {
        throw 'Expected the empty, isolated MAA test mailbox.'
    }
    # Keep the assertion away from a real calendar boundary, without changing the system clock.
    if (([DateTime]::Today.AddDays(1) - [DateTime]::Now) -lt [TimeSpan]::FromSeconds(90)) {
        $midnight=[DateTime]::Today.AddDays(1)
        Start-Sleep -Seconds ([Math]::Ceiling(($midnight-[DateTime]::Now).TotalSeconds)+1)
    }
    $id=[guid]::NewGuid().ToString('N')
    $at=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    $terminal=@{
        id=[guid]::NewGuid().ToString('N'); state='completed'; scope='current'; worker_protocol=1
        created=($at-10); updated=$at; completed=@(1); request=@{task='Award'}
        submission_pending=$false; receipt=$id
        receipts=@(@{id=$id;mode='task';task='Award';confirmed_time=$at;evidence=@('Award:Completed')})
    } | ConvertTo-Json -Compress -Depth 8
    $bytes=[Text.Encoding]::UTF8.GetBytes($terminal)
    $handle=[IO.File]::Open($file,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {
        try { $handle.Write($bytes,0,$bytes.Length) }
        finally { $handle.Dispose() }
        $deadline=[datetime]::UtcNow.AddSeconds(15)
        while ($Result.Current.Name -notmatch '已确认 1 份队列' -and [datetime]::UtcNow -lt $deadline) {
            Start-Sleep -Milliseconds 150
        }
        $reported=Invoke-FixtureTool maa_status @{view='today'}
        if ($Result.Current.Name -notmatch '已确认 1 份队列' -or !$Result.Current.Name.Contains('领奖') -or
            $reported.confirmed -ne 1 -or $reported.items[0].completed_tasks[0] -ne 'Award') {
            throw 'The open receipt view did not follow the simulated completion.'
        }
        Assert-RecentReceipts $ProcessId $Result $at
    } finally {
        if ([IO.File]::ReadAllText($file) -cne $terminal) { throw 'Unexpected mailbox edit. Preserving the record.' }
        [IO.File]::Delete($file)
    }
    $deadline=[datetime]::UtcNow.AddSeconds(15)
    while ($Result.Current.Name -notmatch '已确认 0 份队列' -and [datetime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 150
    }
    if ($Result.Current.Name -notmatch '已确认 0 份队列' -or $Result.Current.Name.Contains('领奖')) {
        throw 'The receipt summary did not return to the empty state.'
    }
    Write-Output 'Open WPF view followed a synthetic terminal receipt and its removal without manual refresh.'
}
function Assert-ReceiptClosed($Button,$Result) {
    # UI Automation Invoke may return before WPF handles the click. Observe
    # both changes without ever invoking the toggle a second time.
    $clock=[Diagnostics.Stopwatch]::StartNew()
    $workflow=Join-Path $TestDir 'workflow.json'
    do {
        if (Test-Path -LiteralPath $workflow) { throw 'Closing the receipt summary created a workflow.' }
        $closed=$Button.Current.Name -eq '今日回执'
        $cleared=$false
        if ($closed) {
            try { $cleared=[string]::IsNullOrEmpty($Result.Current.Name) }
            catch [System.Windows.Automation.ElementNotAvailableException] { $cleared=$true }
            if ($cleared) {
                if (Test-Path -LiteralPath $workflow) { throw 'A workflow appeared during receipt close.' }
                return
            }
        }
        Start-Sleep -Milliseconds 50
    } while ($clock.ElapsedMilliseconds -lt 5000)
    if (!$closed) { throw 'The receipt control did not return to its closed state.' }
    throw 'The receipt control closed but retained the old result.'
}
function Assert-FixturePreview([int] $ProcessId) {
    $invoke=[System.Windows.Automation.InvokePattern]::Pattern
    $button=Find-FixtureControl $ProcessId Preview
    $protected=Find-FixtureControl $ProcessId PreviewProtected
    if ($protected.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') { throw 'Unexpected preview default.' }
    $protected.GetCurrentPattern($toggle).Toggle()
    $button.GetCurrentPattern($invoke).Invoke()
    $text=Find-FixtureControl $ProcessId PreviewResult
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    while (!$text.Current.Name -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 150 }
    if (!$button.Current.IsEnabled -or $text.Current.Name -notmatch '仅预览' -or
        $text.Current.Name -notmatch '保护仓库已开启') { throw "Missing protected preview: $($text.Current.Name)" }
    $preview=Invoke-FixtureTool maa_plan @{scope='current';preserve_inventory=$true}
    if (!$preview.review.native_run_tracking) { throw 'Missing MAA running state subscription.' }
    $brief = Invoke-FixtureTool maa_status @{view='brief'}
    if (!$brief.live -or $brief.activity.state -ne 'idle' -or $brief.gui -or $brief.setup -or $brief.workflow.receipts) {
        throw 'The short status view must report idle with no GUI, setup or receipt details.'
    }
    if ($preview.review.native_timers.state -ne 'off' -or $preview.review.native_timers.enabled_count -ne 0) {
        throw 'A preview must distinguish an empty MAA schedule from an unavailable one.'
    }
    if (!$preview.review.preserve_inventory -or $preview.review.items.Count -ne 1 -or
        $preview.missing_allow.Count -ne 0 -or (Test-Path -LiteralPath (Join-Path $TestDir 'workflow.json'))) {
        throw 'Preview should remain read-only and require no resources.'
    }
    if ($preview.review.state -eq 'ready') {
        if ($preview.start_request.plan_id -cnotmatch '^[a-f0-9]{32}$' -or
            $preview.start_request.scope -ne 'current' -or !$preview.start_request.preserve_inventory -or
            $preview.start_request.PSObject.Properties.Name -contains 'allow') {
            throw 'The hosted preview did not preserve the selected scope and inventory policy.'
        }
        $confirm=Find-FixtureControl $ProcessId ConfirmProtected
        $start=Find-FixtureControl $ProcessId StartProtected
        if ($start.Current.IsEnabled -or $confirm.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') {
            throw 'Protected run was not gated by a separate confirmation.'
        }
        # Only toggle confirmation. Never invoke the run control on a real MAA.
        foreach ($expected in $true,$false) {
            $confirm.GetCurrentPattern($toggle).Toggle()
            $deadline=[DateTime]::UtcNow.AddSeconds(4)
            while ($start.Current.IsEnabled -ne $expected -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
            if ($start.Current.IsEnabled -ne $expected) { throw 'The protected action did not follow its confirmation.' }
        }
        if (Test-Path -LiteralPath (Join-Path $TestDir 'workflow.json')) { throw 'Confirmation alone submitted a job.' }
        'Protected action confirmed and cancelled without starting MAA tasks.'
    } elseif ($preview.PSObject.Properties.Name -contains 'start_request') {
        throw 'A blocked preview must not produce a submission.'
    }
    foreach ($id in 'ConfirmRemaining','StartRemaining') {
        $control=Find-FixtureControl $ProcessId $id 0
        if ($control -and !$control.Current.IsOffscreen) { throw "Ordinary preview exposed $id." }
    }
    (Find-FixtureControl $ProcessId DismissPreview).GetCurrentPattern($invoke).Invoke()
    Assert-ProfilePicker $ProcessId
    $protected.GetCurrentPattern($toggle).Toggle()
    $receipts=Invoke-FixtureTool maa_status @{view='today'}
    if (!$receipts.ok -or $receipts.view -ne 'today' -or $receipts.confirmed -ne 0 -or $receipts.activity -or $receipts.setup) {
        throw 'Expected an empty AA# receipt list without live state.'
    }
    $today=Find-FixtureControl $ProcessId Today
    $today.GetCurrentPattern($invoke).Invoke()
    $result=Find-FixtureControl $ProcessId TodayResult
    foreach ($attempt in 1,2) {
        if ($attempt -eq 2) { (Find-FixtureControl $ProcessId TodayRefresh).GetCurrentPattern($invoke).Invoke() }
        $deadline=[DateTime]::UtcNow.AddSeconds(10)
        while ($result.Current.Name -notmatch '已确认 0 份队列' -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if ($result.Current.Name -notmatch '已确认 0 份队列' -or $result.Current.Name -notmatch '未列出也可能已运行') {
            throw 'No data should never be reported as evidence that the player has not run today.'
        }
    }
    Assert-ReceiptRefresh $ProcessId $result
    $today.GetCurrentPattern($invoke).Invoke()
    Assert-ReceiptClosed $today $result
    Write-Output 'Opened, refreshed and closed AA# daily receipts on an official test host.'
    $day=Find-FixtureControl $ProcessId TimerDetails
    $day.GetCurrentPattern($invoke).Invoke()
    $timers=Find-FixtureControl $ProcessId TimerResult
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    while ($timers.Current.Name -notmatch '未来 24 小时|没有启用定时任务' -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 150
    }
    if ($timers.Current.Name -notmatch '未来 24 小时|没有启用定时任务') { throw 'Missing native timer view.' }
    $history = Find-FixtureControl $ProcessId TimerHistory
    $history.GetCurrentPattern($invoke).Invoke()
    $deadline=[DateTime]::UtcNow.AddSeconds(20)
    while ($timers.Current.Name -notmatch '没有可核对的定时队列记录' -and [DateTime]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 150
    }
    if ($timers.Current.Name -notmatch '过去 24 小时' -or $timers.Current.Name -notmatch '没有可核对的定时队列记录') {
        throw 'The schedule history did not replace the forecast.'
    }
    $history.GetCurrentPattern($invoke).Invoke()
    Write-Output 'Switched between forecast and saved native timer results without submitting a task.'
    Write-Output 'Protected WPF and MCP previews passed without creating a workflow.'
}
function Assert-FixturePreference([bool] $Expected) {
    $settings = (Get-Content -LiteralPath $gui -Raw | ConvertFrom-Json).AnnouncementInfo
    if ($settings.DoNotShow -ne $Expected -or $settings.DoNotShowAgain -ne $false) { throw 'Wrong announcement setting.' }
}
function Assert-NestedPowerShell {
    # A Windows PowerShell subprocess can keep extra copies of an outer
    # harness's handles. Test real EOF while the app remains open.
    $shell = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell/v1.0/powershell.exe'
    $start = [Diagnostics.ProcessStartInfo]::new($shell)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.Environment['AA_TEST_APP'] = $exe
    foreach ($arg in '-NoProfile','-NonInteractive','-Command','$reply = & $env:AA_TEST_APP bootstrap --install-only --json; $reply') {
        $start.ArgumentList.Add($arg)
    }
    $child = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $child.StandardOutput.ReadToEndAsync()
        $stderr = $child.StandardError.ReadToEndAsync()
        if (!$child.WaitForExit(60000)) {
            # The caller itself is still alive. Keep the fixture available
            # for orderly cleanup if its one outstanding launch finishes late.
            $finished = $child.WaitForExit(150000)
            throw "Windows PowerShell exceeded 60 s before exit. Late exit observed: $finished. EOF not tested."
        }
        if (!$stdout.Wait(5000) -or !$stderr.Wait(5000)) {
            throw 'Windows PowerShell exited but the outer harness did not receive EOF.'
        }
        $receipt = $stdout.Result | ConvertFrom-Json
        if ($child.ExitCode -or $stderr.Result -or $receipt.code -ne 'INSTALLED' -or !$receipt.tab_ready -or
            !(Invoke-FixtureTool maa_desktop_status).auto_load) { throw 'Invalid PowerShell launch receipt.' }
    } finally { $child.Dispose() }
}
try {
    $env:MAA_BRIDGE_DIR = $TestDir
    $exe = $FixtureExe
    if ((Invoke-FixtureCli --bundle-info).fixture -ne $true) { throw 'Requires an AASharpFixture executable.' }
    if ($PreviousFixture) {
        # Keep an independent, same-build test client available for cleanup
        # even if the post-install status assertion fails before returning.
        Start-FixtureClient
        $setup = & "$PSScriptRoot/check_installer_receipt.ps1" -FixtureExe $FixtureExe `
            -PreviousFixture $PreviousFixture -TestDir $TestDir -MaaZip $MaaZip
    } else {
        $null = Invoke-FixtureCli install --terminal --json
    }
    $exe = (Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw | ConvertFrom-Json).path
    if (![IO.Path]::GetFullPath($exe).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Not an isolated install.' }
    # Only the registered executable reports guide health. Use the actual
    # installation for all assertions after the installer has returned.
    if ($PreviousFixture) { Close-FixtureClient }
    Start-FixtureClient
    if (!$PreviousFixture) { $setup = Invoke-FixtureCli bootstrap --install-only --maa-zip $MaaZip --json }
    if (!$setup.tab_ready -or !$setup.auto_load -or $setup.ready -or $setup.code -ne 'INSTALLED') { throw 'Unexpected setup receipt.' }
    $loaded = Invoke-FixtureTool maa_desktop_status
    if ($PreviousFixture -and ($loaded.guide_health.matched -ne 1 -or $loaded.guide_health.preserved -ne 1)) {
        throw 'MCP lost the current guide status.'
    }
    if (!$loaded.readiness -or $loaded.readiness.ready -or !$loaded.readiness.next_action) {
        throw 'Loading the host alone must not imply a verified game.'
    }
    $hostId = $loaded.pid
    if ((Get-Process -Id $hostId).Path -ne $maa) { throw 'Wrong host.' }
    $connection = Invoke-FixtureCli mcp --check --json
    if ($connection.code -ne 'LOCAL_MCP_OK' -or !$connection.transport_verified -or
        !$connection.desktop_online -or !$connection.mcp_allowed -or $connection.external_client_checked -or
        $connection.last_game_check_verified -or $connection.protocols.tool_count -le 0) {
        throw 'The MCP check confused a live desktop with a verified game or external connection.'
    }
    $check = Find-FixtureControl $hostId AASharpHideAnnouncements 60
    if (!$check.Current.IsEnabled -or $check.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') { throw 'Unexpected default.' }
    $check.GetCurrentPattern($toggle).Toggle()
    Start-Sleep -Seconds 1
    if ($CheckResourceUpdate -or $CheckCurrentResources) { Assert-ResourceUpdate }
    Stop-FixtureHost
    Assert-FixturePreference $true

    Assert-NestedPowerShell
    Stop-FixtureHost

    $hostId = Start-FixtureHost $false
    Start-Sleep -Seconds 4
    if ($CheckResourceUpdate -or $CheckCurrentResources) { Assert-ResourceUpdate -AfterRestart }
    if (Find-FixtureControl $hostId AASharpHideAnnouncements 0) { throw 'Hidden announcement reopened.' }
    Open-FixtureTab $hostId
    Assert-FixtureControlAccess $hostId
    Assert-FixturePreview $hostId
    # The first native tick is 30 seconds after initialization. The forecast
    # can report this minute even with all timers off. A tick is not a run.
    $deadline = [DateTime]::UtcNow.AddSeconds(48)
    do {
        $clock = Invoke-FixtureTool maa_schedule
        if ($clock.last_timer_minute) { break }
        Start-Sleep -Seconds 2
    } while ([DateTime]::UtcNow -lt $deadline)
    $minute = [datetime]::MinValue
    if (![DateTime]::TryParseExact([string]$clock.last_timer_minute,"yyyy-MM-dd'T'HH:mm",
        [Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::None,[ref]$minute) -or
        [Math]::Abs(([datetime]::Now-$minute).TotalMinutes) -gt 2 -or
        $clock.enabled_count -ne 0 -or $clock.next -or $clock.recent.runs.Count -ne 0) {
        throw 'Native timer clock was unavailable, stale, or counted as a run.'
    }
    Write-Output 'Read a live MAA timer tick without enabling a timer or recording a run.'
    # The fixture must re-enable MCP to request a clean shutdown. Put back
    # exactly what this instance saved when the box was off, then boot from it.
    Stop-FixtureHost
    Assert-FixtureProfileOrder
    [IO.File]::WriteAllText((Join-Path $TestDir 'mcp-access.json'),$script:offSetting)
    $hostId = Start-FixtureHost $false -ControlOff
    Open-FixtureTab $hostId
    $access = (Find-FixtureControl $hostId Access).GetCurrentPattern($toggle)
    if ($access.Current.ToggleState -ne 'Off') { throw 'Access and the restarted host disagree.' }
    $access.Toggle()
    if (!(Invoke-FixtureTool maa_desktop_status).authorized) { throw 'Fixture access not restored after restart.' }
    Write-Output 'A second MAA process read the saved Off preference. Both the UI and the MCP endpoint agreed.'
    (Find-FixtureControl $hostId ShowAnnouncements).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $check = Find-FixtureControl $hostId AASharpHideAnnouncements
    if ($check.GetCurrentPattern($toggle).Current.ToggleState -ne 'On') { throw 'Manual view lost preference.' }
    $check.GetCurrentPattern($toggle).Toggle()
    Start-Sleep -Seconds 1
    Stop-FixtureHost
    Assert-FixturePreference $false

    $hostId = Start-FixtureHost $true
    $check = Find-FixtureControl $hostId AASharpHideAnnouncements
    if ($check.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') { throw 'Restored dialog is still checked.' }
    if ($CheckResourceUpdate -or $CheckCurrentResources) {
        $check.GetCurrentPattern($toggle).Toggle()
        Start-Sleep -Seconds 1
        Stop-FixtureHost
        Assert-MirrorNotice
    }
    'Direct launch, scheduled-wake arguments, persistent announcement suppression and manual view passed.'
} finally {
    try {
        if ($script:client -and (Test-Path -LiteralPath $maa) -and
            (Get-Process -Name MAA -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $maa })) {
            Stop-FixtureHost
        }
    } finally {
        try { Close-FixtureClient } finally {
            $env:MAA_BRIDGE_DIR = $oldDir
            Write-Host "Fixture files: $TestDir"
        }
    }
}
