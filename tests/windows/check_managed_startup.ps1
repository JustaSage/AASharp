#Requires -Version 7.0
# SPDX-License-Identifier: AGPL-3.0-only
# Interactive WPF smoke test using an isolated fixture and the full official Windows ZIP.
# Does not connect to an emulator, modify scheduled tasks or accept a user agreement.
param(
    [Parameter(Mandatory)][string] $FixtureExe,
    [Parameter(Mandatory)][string] $MaaZip,
    [string] $TestDir = (Join-Path ([IO.Path]::GetTempPath()) ('AA# WPF ' + [Guid]::NewGuid().ToString('N')))
)
$ErrorActionPreference = 'Stop'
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
function Stop-FixtureHost {
    $status = & $exe desktop-status --json | ConvertFrom-Json
    if (!$status.ok) { return }
    $target = Get-Process -Id $status.pid
    if ($target.Path -ne $maa) { throw 'Refusing to close a different host.' }
    $null = Invoke-FixtureCli shutdown (ConvertTo-Json -Compress @{pid=$target.Id}) --json
    if (!$target.WaitForExit(15000)) { throw 'Test MAA did not exit.' }
}
function Start-FixtureHost([bool] $Wake) {
    $options = @{FilePath=$maa; WorkingDirectory=(Split-Path -LiteralPath $maa); PassThru=$true; WindowStyle='Hidden'}
    if ($Wake) { $options.ArgumentList = @('--skip-startup-auto-run','--keep-awake','10') }
    $proc = Start-Process @options
    $deadline = [DateTime]::UtcNow.AddSeconds(45)
    do {
        if ($proc.HasExited) { throw 'MAA exited before loading AA#.' }
        $status = & $exe desktop-status --json | ConvertFrom-Json
        if ($status.tab_ready -and $status.pid -eq $proc.Id) { break }
        Start-Sleep -Milliseconds 300
    } while ([DateTime]::UtcNow -lt $deadline)
    if (!$status.auto_load -or !$status.private_maa -or !$status.tab_ready -or $proc.Id -ne $status.pid) { throw 'AA# did not load.' }
    $plan = Invoke-FixtureCli call maa_schedule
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
        if (!$child.WaitForExit(60000) -or !$stdout.Wait(5000) -or !$stderr.Wait(5000)) {
            throw 'MAA retained an outer harness pipe.'
        }
        $receipt = $stdout.Result | ConvertFrom-Json
        if ($child.ExitCode -or $stderr.Result -or $receipt.code -ne 'INSTALLED' -or !$receipt.tab_ready -or
            !(Invoke-FixtureCli desktop-status --json).auto_load) { throw 'Invalid PowerShell launch receipt.' }
    } finally { $child.Dispose() }
}
try {
    $env:MAA_BRIDGE_DIR = $TestDir
    $exe = $FixtureExe
    if ((Invoke-FixtureCli --bundle-info).fixture -ne $true) { throw 'Requires an AASharpFixture executable.' }
    $null = Invoke-FixtureCli install --terminal --json
    $exe = (Get-Content -LiteralPath (Join-Path $root 'current.json') -Raw | ConvertFrom-Json).path
    if (![IO.Path]::GetFullPath($exe).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Not an isolated install.' }
    $setup = Invoke-FixtureCli bootstrap --install-only --maa-zip $MaaZip --json
    if (!$setup.tab_ready -or !$setup.auto_load -or $setup.ready -or $setup.code -ne 'INSTALLED') { throw 'Unexpected setup receipt.' }
    $hostId = (Invoke-FixtureCli desktop-status --json).pid
    if ((Get-Process -Id $hostId).Path -ne $maa) { throw 'Wrong host.' }
    $check = Find-FixtureControl $hostId AASharpHideAnnouncements 60
    if (!$check.Current.IsEnabled -or $check.GetCurrentPattern($toggle).Current.ToggleState -ne 'Off') { throw 'Unexpected default.' }
    $check.GetCurrentPattern($toggle).Toggle()
    Start-Sleep -Seconds 1
    Stop-FixtureHost
    Assert-FixturePreference $true

    Assert-NestedPowerShell
    Stop-FixtureHost

    $hostId = Start-FixtureHost $false
    Start-Sleep -Seconds 4
    if (Find-FixtureControl $hostId AASharpHideAnnouncements 0) { throw 'Hidden announcement reopened.' }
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
    'Direct launch, scheduled-wake arguments, persistent announcement suppression and manual view passed.'
} finally {
    try {
        if ($exe -and $exe -ne $FixtureExe -and (Test-Path -LiteralPath $maa)) { Stop-FixtureHost }
    } finally {
        $env:MAA_BRIDGE_DIR = $oldDir
        Write-Host "Fixture files: $TestDir"
    }
}
