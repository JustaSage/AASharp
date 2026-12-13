#Requires -Version 7.0
# SPDX-License-Identifier: CC0-1.0
# Layout-only WPF regression. No app process, installation or desktop window.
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
'AA# tab passed narrow, default and wide WPF layout checks, collapsed and expanded.'
