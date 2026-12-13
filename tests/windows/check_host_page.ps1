#Requires -Version 7.0
# SPDX-License-Identifier: CC0-1.0
# WPF layout and confirmation regression. No installation, MAA process or desktop window.
param([string] $FixtureBridge)
$ErrorActionPreference='Stop'
if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'STA') { throw 'Run pwsh -STA.' }
Add-Type -AssemblyName PresentationFramework
$source = "$PSScriptRoot/../../maa-arknights-assistant/bridge/windows/HostPage.xaml"
$view = [System.Windows.Markup.XamlReader]::Parse([IO.File]::ReadAllText($source))
function Get-PageControl([string] $Name) {
    $control = $view.FindName($Name)
    if (!$control) { throw "Missing $Name" }
    return $control
}
function Assert-Layout([int] $Width, [string[]] $Controls) {
    $size = [Windows.Size]::new($Width, 490)
    $view.Measure($size)
    $view.Arrange([Windows.Rect]::new($size))
    $view.UpdateLayout()
    if ($view.Content.ScrollableWidth -gt 0) { throw "Horizontal overflow at $Width" }
    $areas = @{}
    foreach ($name in $Controls) {
        $c = Get-PageControl $name
        if ($c.ActualWidth -le 0 -or $c.ActualHeight -le 0) { throw "Missing layout for $name" }
        $origin = $c.TranslatePoint([Windows.Point]::new(0,0), $view)
        $area = [Windows.Rect]::new($origin,$c.RenderSize)
        if ($area.Left -lt -1 -or $area.Right -gt ($Width+1)) { throw "Clipped $name at $Width" }
        foreach ($key in $areas.Keys) {
            $overlap = [Windows.Rect]::Intersect($area,$areas[$key])
            if ($overlap.Width -gt 1 -and $overlap.Height -gt 1) { throw "$name overlaps $key at $Width" }
        }
        $areas[$name] = $area
    }
}

$normal = 'Access','Stop','Progress','PreviewScope','PreviewProtected','Preview','TimerDetails','Verify','Setup'
$details = 'RunDetails','PreviewRemaining','PreviewBody','TimerBody'
foreach ($name in $details) {
    if ((Get-PageControl $name).Visibility -ne 'Collapsed') { throw "Unexpected $name on first launch." }
}
foreach ($width in 720,872,1152) { Assert-Layout $width $normal }
foreach ($name in $details) { (Get-PageControl $name).Visibility='Visible' }
(Get-PageControl RunDetails).Text = "已核对完成 1 / 2`n晚班 · 已完成`n夜班 B · 尚未开始"
(Get-PageControl PreviewResult).Text = "仅预览 · 1 份配置`n保护仓库已开启。`n夜班 B · 唤醒、领奖"
(Get-PageControl TimerResult).Text = "未来 24 小时`n23:55 · 夜班 B`n00:05 · 默认"
foreach ($width in 720,872,1152) { Assert-Layout $width ($normal + $details) }
if ((Get-PageControl RemainingActions).Visibility -ne 'Collapsed' -or
    (Get-PageControl ConfirmRemaining).IsChecked -or (Get-PageControl StartRemaining).IsEnabled -or
    (Get-PageControl StartRemaining).IsDefault) { throw 'Start must be disabled without an explicit confirmation.' }
(Get-PageControl PreviewOptions).Visibility = 'Collapsed'
(Get-PageControl PreviewHint).Text = '沿用上次任务设置，已开启保护仓库。'
(Get-PageControl RemainingActions).Visibility = 'Visible'
(Get-PageControl StartRemaining).Content = '继续 7 份配置'
$review = 'Stop','RunDetails','PreviewRemaining','PreviewResult','ConfirmRemaining','StartRemaining','TimerDetails'
foreach ($width in 720,872,1152) { Assert-Layout $width $review }
'AA# tab passed narrow, default and wide WPF layout checks, collapsed and expanded.'

if ($FixtureBridge) {
    # Exercise the real control handlers only in the fixture assembly. The
    # host, startup hook and task submission method are never invoked here.
    $flags = [Reflection.BindingFlags]'Static,NonPublic'
    $oldDir = $env:MAA_BRIDGE_DIR
    $isolated = [IO.Directory]::CreateTempSubdirectory('AA# page ')
    try {
        $env:MAA_BRIDGE_DIR = $isolated.FullName
        $assembly = [Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $FixtureBridge).ProviderPath)
        $cli = $assembly.GetType('AASharp.Cli',$true)
        if ($cli.GetField('FixtureBuild',$flags).GetRawConstantValue() -ne $true) { throw 'Requires a fixture build.' }
        $reviewType = $assembly.GetType('AASharp.RemainingReview',$true)
        $json = @'
{"ok":true,"scope":"profiles","hazards":[],"missing_allow":[],
 "remaining_request":{"scope":"profiles","profiles":["B"],"remaining_from":"test"},
 "review":{"state":"ready","busy":false,"preserve_inventory":false,
 "items":[{"state":"ready","profile":"B","tasks":["StartUp","Award"],"issues":[],"uses":[],"hazards":[],"missing_allow":[]}]}}
'@
        $model = [Text.Json.Nodes.JsonNode]::Parse($json)
        $pending = $reviewType.GetMethod('FromPlan').Invoke($null,[object[]]@($model,'test'))
        if (!$pending) { throw 'Missing confirmation object.' }
        $cli.GetField('hostPage',$flags).SetValue($null,$view)
        $cli.GetField('previewRun',$flags).SetValue($null,'test')
        $cli.GetField('reviewedTail',$flags).SetValue($null,$pending)
        $confirm = Get-PageControl ConfirmRemaining
        $button = Get-PageControl StartRemaining
        $changed = $cli.GetMethod('ConfirmRemainingChanged',$flags)
        foreach ($choice in $true,$false,$true) {
            $confirm.IsChecked = $choice
            $changed.Invoke($null,[object[]]@($confirm))
            if ($button.IsEnabled -ne $choice) { throw 'Confirmation and button disagree.' }
        }
        $event = $view.GetType().GetEvent('Unloaded')
        $handler = [Delegate]::CreateDelegate($event.EventHandlerType,$cli.GetMethod('PageUnloaded',$flags))
        $event.AddEventHandler($view,$handler)
        $view.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.FrameworkElement]::UnloadedEvent))
        if ($button.IsEnabled -or $confirm.IsChecked -or (Get-PageControl PreviewBody).Visibility -ne 'Collapsed' -or
            (Get-PageControl PreviewOptions).Visibility -ne 'Visible' -or $null -ne $pending.Take('test',$true)) {
            throw 'A reviewed action survived navigation.'
        }
        if ($isolated.GetFileSystemInfos().Count) { throw 'Layout test should not write state.' }
        'Confirmation followed the checkbox. Unloading the page invalidated the review. No tasks submitted.'
    } finally {
        $env:MAA_BRIDGE_DIR = $oldDir
        if (!$isolated.GetFileSystemInfos().Count) { $isolated.Delete($false) }
    }
}
