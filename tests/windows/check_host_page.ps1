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

$normal = 'McpHint','CheckMcp','Copy','Access','Today','Stop','Progress','PreviewScope','PreviewProtected','Preview','TimerDetails','TimerHistory','Verify','Setup'
$details = 'RunDetails','PreviewRemaining','PreviewBody','TimerBody','TodayBody'
foreach ($name in $details) {
    if ((Get-PageControl $name).Visibility -ne 'Collapsed') { throw "Unexpected $name on first launch." }
}
foreach ($width in 720,872,1152) { Assert-Layout $width $normal }
if ((Get-PageControl ProfilePicker).Visibility -ne 'Collapsed' -or (Get-PageControl PreviewScope).Items.Count -ne 4) {
    throw 'The explicit profile picker should be separate from the read-only inventory.'
}
if ((Get-PageControl McpDetails).Visibility -ne 'Collapsed' -or (Get-PageControl CopyMcpTest).Visibility -ne 'Collapsed') {
    throw 'Connection check result visible before user action.'
}
(Get-PageControl McpDetails).Visibility = 'Visible'
(Get-PageControl CopyMcpTest).Visibility = 'Visible'
(Get-PageControl McpResult).Text = "17:45:00  ·  已核对 28 个工具。本机已连通 MAA。`n将验证提示发给助手，确认它也能连接。"
foreach ($width in 720,872,1152) { Assert-Layout $width ($normal + @('McpResult','CopyMcpTest')) }
foreach ($name in $details) { (Get-PageControl $name).Visibility='Visible' }
(Get-PageControl TodayResult).Text = "2026-12-13 · 截至 21:40 · AA# 已确认 2 份队列，来自 2 轮任务`n21:39 · 晚班 · 唤醒、领奖、作战`n20:31 · 早班 · 唤醒、领奖、作战、公招、基建"
foreach ($width in 720,872,1152) { Assert-Layout $width ($normal + @('TodayGame','TodayRange','TodayRefresh','TodayResult')) }
(Get-PageControl RunDetails).Text = "已核对完成 1 / 2`n晚班 · 已完成 · 唤醒、领奖、作战、信用商店、公招、基建`n夜班 B · 尚未开始`n回执未提供作战次数、掉落或实际消耗。"
(Get-PageControl PreviewResult).Text = "仅预览 · 1 份配置`n保护仓库已开启。`n夜班 B · 唤醒、领奖"
(Get-PageControl TimerResult).Text = "未来 24 小时`n23:55 · 夜班 B`n00:05 · 默认"
foreach ($width in 720,872,1152) { Assert-Layout $width ($normal + $details) }
if ((Get-PageControl ProtectedActions).Visibility -ne 'Collapsed' -or
    (Get-PageControl ConfirmProtected).IsChecked -or (Get-PageControl StartProtected).IsEnabled -or
    (Get-PageControl StartProtected).IsDefault) { throw 'Unexpected protected action at rest.' }
(Get-PageControl ProtectedActions).Visibility = 'Visible'
(Get-PageControl ProtectedNote).Text = '将核对并同步全部已登录账号，逐号执行。每个账号都可能消耗现有理智。'
(Get-PageControl StartProtected).Content = '运行全部已登录账号'
foreach ($width in 720,872,1152) {
    Assert-Layout $width ($normal + @('PreviewResult','ProtectedNote','ConfirmProtected','StartProtected'))
}
(Get-PageControl ProtectedActions).Visibility = 'Collapsed'
if ((Get-PageControl RemainingActions).Visibility -ne 'Collapsed' -or
    (Get-PageControl ConfirmRemaining).IsChecked -or (Get-PageControl StartRemaining).IsEnabled -or
    (Get-PageControl StartRemaining).IsDefault) { throw 'Start must be disabled without an explicit confirmation.' }
(Get-PageControl PreviewOptions).Visibility = 'Collapsed'
(Get-PageControl PreviewHint).Text = '沿用上次任务设置，已开启保护仓库。'
(Get-PageControl RemainingActions).Visibility = 'Visible'
(Get-PageControl StartRemaining).Content = '继续 7 份配置'
$review = 'Stop','RunDetails','PreviewRemaining','PreviewResult','ConfirmRemaining','StartRemaining','TimerDetails','TimerHistory'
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
        $summary = [Text.Json.Nodes.JsonNode]::Parse(@'
{"scope":"all","confirmed":1,"items":[
 {"state":"completed","index":1,"completed_tasks":["StartUp","Fight","Award"]},
 {"state":"check","index":2,"review_step":{"operation":"switch","state":"result_unknown","switch_confirmed":false,"next_action":"check_account"}}]}
'@)
        $summaryText = $cli.GetMethod('ProgressText',$flags).Invoke($null,[object[]]@($summary,$true))
        if (!$summaryText.Contains('第 1 个账号 · 已完成 · 唤醒、作战、领奖') -or
            !$summaryText.Contains('第 2 个账号 · 结果待核对') -or !$summaryText.Contains('请先核对游戏当前账号') -or
            !$summaryText.Contains('回执未提供作战次数')) {
            throw "Incomplete account summary $summaryText"
        }
        (Get-PageControl RunDetails).Text = $summaryText
        foreach ($width in 720,872,1152) { Assert-Layout $width $review }
        $rotation = [Text.Json.Nodes.JsonNode]::Parse(@'
{"scope":"profiles","confirmed":1,"rotation":{"state":"tracked","confirmed":2,"total":2,"earlier_confirmed":1,
 "earlier":[{"rotation_index":1,"profile":"早班","completed_tasks":["StartUp","Fight"],"confirmed_at":"2026-01-02T23:11:00.000+08:00","confirmed_day_offset":-1}]},
 "items":[{"state":"completed","index":1,"rotation_index":2,"profile":"晚班","completed_tasks":["StartUp","Award"]}]}
'@)
        $rotationText = $cli.GetMethod('ProgressText',$flags).Invoke($null,[object[]]@($rotation,$true))
        foreach ($phrase in '整次轮换已确认 2 / 2','1. 早班 · 接续前已完成 · 唤醒、作战','昨天 23:11',
                '本次接续 · 已核对完成 1 / 1','2. 晚班 · 已完成 · 唤醒、领奖','回执未提供作战次数') {
            if (!$rotationText.Contains($phrase)) { throw "Missing $phrase in $rotationText" }
        }
        (Get-PageControl RunDetails).Text = $rotationText
        foreach ($width in 720,872,1152) { Assert-Layout $width $review }
        $rotation['handoff'] = [Text.Json.Nodes.JsonNode]::Parse(@'
{"state":"waiting","phase":"restore_profile","expires_at":"2026-01-03T00:01:28.000+08:00","expires_day_offset":0}
'@)
        $waitingText = $cli.GetMethod('ProgressText',$flags).Invoke($null,[object[]]@($rotation,$true))
        if (!$waitingText.Contains('等待 MAA 恢复初始配置') -or !$waitingText.Contains('今天 00:01:28') -or
            !$waitingText.Contains('整次轮换已确认 2 / 2')) { throw "Restore and queue progress mixed $waitingText" }
        (Get-PageControl RunDetails).Text = $waitingText
        foreach ($width in 720,872,1152) { Assert-Layout $width $review }
        $reviewType = $assembly.GetType('AASharp.RemainingReview',$true)
        $json = @'
{"ok":true,"scope":"profiles","hazards":[],"missing_allow":[],
 "remaining_request":{"scope":"profiles","profiles":["B"],"remaining_from":"test"},
 "review":{"state":"ready","busy":false,"preserve_inventory":false,
 "rotation":{"state":"tracked","confirmed":1,"total":2,"completed_items":[{"rotation_index":1,"profile":"A"}]},
 "items":[{"state":"ready","profile":"B","rotation_index":2,"tasks":["StartUp","Award"],"combat":[],"issues":[],"uses":[],"hazards":[],"missing_allow":[]}]}}
'@
        $model = [Text.Json.Nodes.JsonNode]::Parse($json)
        $preview=$cli.GetMethod('ReviewText',$flags).Invoke($null,[object[]]@($model,$true))
        if (!$preview.Contains('已完成 1 / 2') -or !$preview.Contains('1. A') -or !$preview.Contains('2. B  唤醒 → 领奖') -or
            $preview.IndexOf('1. A') -ge $preview.IndexOf('本次只继续') -or $preview.IndexOf('本次只继续') -ge $preview.IndexOf('2. B')) {
            throw "Previous work mixed into remaining selection $preview"
        }
        (Get-PageControl PreviewResult).Text=$preview
        foreach ($width in 720,872,1152) { Assert-Layout $width $review }
        $illustration = [Text.Json.Nodes.JsonNode]::Parse(@'
{"ok":true,"scope":"profiles","review":{"state":"ready","restore_profile":"初始",
 "today":{"matching_profiles":1,"limited":true},
 "items":[{"profile":"早班","tasks":["StartUp","Award","Fight"],"combat":[],"today":[
   {"source":"aa_workflow","matching_tasks":["Award"],"count":2,"last_match_at":"2026-12-13T08:20:00.000+08:00","last_match_day_offset":0},
   {"source":"maa_native_timer","matching_tasks":["Fight"],"count":1,"last_match_at":"2026-12-13T09:30:00.000+08:00","last_match_day_offset":0}]}]}}
'@)
        $example=$cli.GetMethod('ReviewText',$flags).Invoke($null,[object[]]@($illustration,$true))
        if (!$example.Contains('1 份同名配置') -or !$example.Contains('AA# · 已完成过 领奖 · 2 份回执') -or
            !$example.Contains('MAA 定时 · 已完成过 作战 · 1 份回执') -or !$example.Contains('今日回执可能不全')) {
            throw 'The preview must keep two sources separate for one matching profile.'
        }
        (Get-PageControl PreviewResult).Text=$example
        foreach ($width in 720,872,1152) { Assert-Layout $width $review }
        $pending = $reviewType.GetMethod('FromPlan').Invoke($null,[object[]]@($model,'test'))
        if (!$pending) { throw 'Missing confirmation object.' }
        $cli.GetField('hostPage',$flags).SetValue($null,$view)
        $openDay=$cli.GetMethod('ShowToday',$flags)
        $closeDay=$cli.GetMethod('CloseToday',$flags)
        $observeDay=$cli.GetMethod('FollowToday',$flags)
        function Wait-DayRender([Threading.Tasks.Task] $Work) {
            $deadline=[datetime]::UtcNow.AddSeconds(7)
            while (!$Work.IsCompleted -and [datetime]::UtcNow -lt $deadline) {
                $view.Dispatcher.Invoke([Action]{},[Windows.Threading.DispatcherPriority]::Background)
                Start-Sleep -Milliseconds 5
            }
            if (!$Work.IsCompletedSuccessfully) { throw "Receipt view did not render. $($Work.Exception)" }
        }
        $before=[DateTimeOffset]::new(2027,1,1,23,59,50,[TimeSpan]::Zero)
        $nextDay=$before.AddSeconds(10)
        $utc=[TimeZoneInfo]::Utc
        $seconds=$before.ToUnixTimeSeconds()
        $blank=[Text.Json.Nodes.JsonNode]::Parse('{"state":"idle"}')
        $sample=@{
            id=('a'*32);state='completed';scope='current';worker_protocol=1
            request=@{task='Award'};created=($seconds-60);updated=$seconds;completed=@(1)
            receipt=('b'*32);submission_pending=$false
            receipts=@(@{id=('b'*32);mode='task';task='Award';confirmed_time=$seconds;evidence=@('Award:Completed')})
        }
        $completed=[Text.Json.Nodes.JsonNode]::Parse(($sample|ConvertTo-Json -Compress -Depth 8))
        $dayResult=Get-PageControl TodayResult
        $priorContext=[Threading.SynchronizationContext]::Current
        try {
            [Threading.SynchronizationContext]::SetSynchronizationContext(
                [Windows.Threading.DispatcherSynchronizationContext]::new($view.Dispatcher))
            $closeDay.Invoke($null,@())
            $openDay.Invoke($null,[object[]]@($false))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($blank,$before,$utc,'')))
            if (!$dayResult.Text.Contains('已确认 0 份队列')) { throw 'Initial receipt count should be zero.' }
            # Keep the run ID, state, day and zone constant. Only the number of
            # confirmed queues should wake the view during the same active run.
            $running=@{
                id=('c'*32);state='preparing';scope='profiles';worker_protocol=1
                request=@{scope='profiles';profiles=@('First','Second')};profile_phases=@($false,$false)
                total=2;created=($seconds-60);updated=$seconds;submission_pending=$false
                completed=@();receipts=@()
            }
            foreach ($position in 1,2) {
                $running.index=$position
                $running.receipt=$position.ToString()*32
                $running.completed+=$position
                $running.receipts+=@{
                    id=$running.receipt;index=$position;mode='switch';account_verification='selected_row'
                    confirmed_time=($seconds-2+$position);evidence=@('StartUp:Completed')
                }
                $item=[Text.Json.Nodes.JsonNode]::Parse(($running|ConvertTo-Json -Compress -Depth 8))
                Wait-DayRender ($observeDay.Invoke($null,[object[]]@($item,$before,$utc,'')))
                if (!$dayResult.Text.Contains("已确认 $position 份队列") -or !$dayResult.Text.Contains('First') -or
                    $dayResult.Text.Contains('Second') -ne ($position -eq 2)) {
                    throw "The open view missed a completion in the same active run. $($dayResult.Text)"
                }
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$before,$utc,'')))
            if (!$dayResult.Text.Contains('已确认 1 份队列') -or !$dayResult.Text.Contains('领奖')) {
                throw "A new completion did not appear while the panel stayed open. $($dayResult.Text)"
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$utc,'')))
            if (!$dayResult.Text.Contains('2027-01-02') -or !$dayResult.Text.Contains('已确认 0 份队列') -or
                $dayResult.Text.Contains('领奖')) { throw 'Midnight left yesterday''s result on screen.' }
            $toggle=$cli.GetMethod('ChangeReceiptPeriod',$flags)
            $toggle.Invoke($null,[object[]]@('TodayRange'))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$utc,'')))
            if (!$dayResult.Text.Contains('近 24 小时') -or !$dayResult.Text.Contains('01-01 23:59 · AA#') -or
                !$dayResult.Text.Contains('领奖') -or (Get-PageControl TodayRange).Content -ne '只看今日 AA#') {
                throw 'Rolling window did not retain the previous calendar day.'
            }
            foreach ($width in 720,872,1152) {
                Assert-Layout $width ($review + @('TodayGame','TodayRange','TodayRefresh','TodayResult'))
            }
            # Use midday so the next refresh cannot be caused by a date change.
            $nearExpiry=$before.AddHours(12)
            $noon=$completed.DeepClone()
            foreach ($key in 'created','updated') { $noon[$key]=[Text.Json.Nodes.JsonValue]::Create([long]($seconds-43200)) }
            $noon['receipts'][0]['confirmed_time']=[Text.Json.Nodes.JsonValue]::Create([long]($seconds-43200))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($noon,$nearExpiry,$utc,'')))
            if (!$dayResult.Text.Contains('领奖')) { throw 'Lost a receipt exactly 24 hours old.' }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($noon,$nearExpiry.AddMinutes(1),$utc,'')))
            if ($dayResult.Text.Contains('领奖') -or !$dayResult.Text.Contains('已确认 0 份队列')) {
                throw 'The rolling window failed to expire the previous day.'
            }
            # The same UTC minute straddles different game days. Exercise a
            # clock change while the first background read is still in flight.
            $toggle.Invoke($null,[object[]]@('TodayGame'))
            $cutoff=$nextDay.AddHours(11)
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$utc,'Official')))
            if (!$dayResult.Text.Contains('游戏日 2027-01-02') -or !$dayResult.Text.Contains('领奖') -or
                !$dayResult.Text.Contains('Official') -or (Get-PageControl TodayGame).Content -ne '只看今日 AA#') {
                throw "Failed to change directly from rolling to game day. $($dayResult.Text)"
            }
            foreach ($width in 720,872,1152) {
                Assert-Layout $width ($review + @('TodayGame','TodayRange','TodayRefresh','TodayResult'))
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff.AddSeconds(-1),$utc,'YoStarEN')))
            if (!$dayResult.Text.Contains('游戏日 2027-01-01') -or !$dayResult.Text.Contains('领奖')) {
                throw 'The open view missed the day before the server reset.'
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'YoStarEN')))
            if (!$dayResult.Text.Contains('游戏日 2027-01-02') -or $dayResult.Text.Contains('领奖')) {
                throw 'A receipt from the previous game day survived the 04:00 reset.'
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'Official')))
            if (!$dayResult.Text.Contains('领奖') -or $dayResult.Text.Contains('YoStarEN')) {
                throw 'A client change in the same minute must redraw the receipt view.'
            }
            $inFlight=$observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'Bilibili'))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'YoStarEN')))
            Wait-DayRender $inFlight
            if (!$dayResult.Text.Contains('YoStarEN') -or $dayResult.Text.Contains('领奖')) {
                throw 'A late result replaced the selected reference clock.'
            }
            $inFlight=$observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'Official'))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'unknown')))
            Wait-DayRender $inFlight
            if (!$dayResult.Text.Contains('无法确定') -or $dayResult.Text.Contains('领奖') -or
                !(Get-PageControl TodayRefresh).IsEnabled) { throw 'No fallback is safe for an unknown clock.' }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'Official')))
            if (!$dayResult.Text.Contains('领奖')) { throw 'Missing client recovery required closing the panel.' }
            $toggle.Invoke($null,[object[]]@('TodayGame'))
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$cutoff,$utc,'')))
            if ($dayResult.Text.Contains('游戏日') -or $dayResult.Text.Contains('领奖')) {
                throw 'Switching from game day to local day did not return to AA# today.'
            }
            Write-Output 'Receipt game day: midnight, server reset, same-minute change, stale and unknown clock checks passed.'
            $toggle.Invoke($null,[object[]]@('TodayGame'))
            $closeDay.Invoke($null,@())
            $openDay.Invoke($null,[object[]]@($false))
            if ((Get-PageControl TodayGame).Content -ne '按游戏日看' -or (Get-PageControl TodayRange).Content -ne '合看近 24 小时') {
                throw 'Reopening the daily view must restore its original scope.'
            }
            $west=[TimeZoneInfo]::CreateCustomTimeZone('West',[TimeSpan]::FromHours(-1),'West','West')
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$west,'')))
            if (!$dayResult.Text.Contains('2027-01-01') -or !$dayResult.Text.Contains('领奖')) {
                throw 'Changing the display zone did not re-evaluate the date.'
            }
            $cli.GetMethod('TodayUnavailable',$flags).Invoke($null,@())
            if ($dayResult.Text.Contains('领奖') -or !(Get-PageControl TodayRefresh).IsEnabled) {
                throw 'A read failure left a stale entry or disabled manual refresh.'
            }
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$west,'')))
            if (!$dayResult.Text.Contains('领奖')) { throw 'An unchanged record did not recover after a read failure.' }
            $oldRead=$observeDay.Invoke($null,[object[]]@($blank,$nextDay,$utc,''))
            $closeDay.Invoke($null,@())
            Wait-DayRender $oldRead
            Wait-DayRender ($observeDay.Invoke($null,[object[]]@($completed,$nextDay,$west,'')))
            if ($dayResult.Text -or (Get-PageControl TodayBody).Visibility -ne 'Collapsed') {
                throw 'A late reply or hidden poll repopulated the closed panel.'
            }
            'WPF receipt panel followed completion, midnight, zone change, read recovery and close.'
        } finally { [Threading.SynchronizationContext]::SetSynchronizationContext($priorContext) }
        $allowed = $cli.GetField('AllowMcp',$flags)
        $allowed.SetValue($null,$true)
        $cli.GetMethod('BindPageChoices',$flags).Invoke($null,@())
        $prompt=$cli.GetField('AssistantCheckPrompt',$flags).GetRawConstantValue()
        if ($prompt -notmatch 'maa_desktop_status' -or $prompt -notmatch 'connection_label' -or
            $prompt -match 'aa# |maa_start|maa_setup|maa_verify|\\|https?://') {
            throw 'Verification prompt should only request the read-only MCP status.'
        }
        $copyPrompt=$cli.GetMethod('CopyMcpPrompt',$flags)
        $readLabel=$cli.GetMethod('CurrentConnectionLabel',$flags)
        $readClipboard=$cli.GetProperty('FixtureClipboard',$flags)
        $line=$cli.GetField('checkedMcp',$flags)
        $copyPrompt.Invoke($null,@())
        if ($readLabel.Invoke($null,@()) -or $readClipboard.GetValue($null)) { throw 'No local check yet.' }
        $line.SetValue($null,'本机已连通 MAA。')
        $oldLabel=''
        foreach ($attempt in 1,2) {
            $copyPrompt.Invoke($null,@())
            $label=$readLabel.Invoke($null,@())
            if ($label -cnotmatch '^[A-Z2-9]{3}-[A-Z2-9]{3}$' -or $label -eq $oldLabel -or
                !$readClipboard.GetValue($null).Equals($prompt) -or $prompt.Contains($label) -or
                !(Get-PageControl McpResult).Text.Contains($label)) { throw 'The prompt gave the answer away or failed to rotate.' }
            $oldLabel=$label
        }
        foreach ($width in 720,872,1152) {
            Assert-Layout $width ($review + @('McpHint','CheckMcp','Copy','Access','McpResult','CopyMcpTest'))
            $result = Get-PageControl McpResult
            if ($result.ActualHeight -gt 3*$result.FontSize) { throw "The label wrapped to an extra line at $width." }
        }
        $cli.GetField('ConnectionLabels',$flags).GetValue($null).Clear()
        $cli.GetMethod('ExpireMcpLabel',$flags).Invoke($null,@())
        if ($readLabel.Invoke($null,@()) -or !(Get-PageControl McpResult).Text.Contains('过期') -or
            (Get-PageControl McpResult).Text.Contains($oldLabel)) { throw 'The expired label remained visible.' }
        $copyPrompt.Invoke($null,@())
        $cli.GetField('previewRun',$flags).SetValue($null,'test')
        $cli.GetField('reviewedTail',$flags).SetValue($null,$pending)
        $cache = $cli.GetField('PageReviews',$flags).GetValue($null)
        $stampType = $cli.GetNestedType('ReviewedPlan',[Reflection.BindingFlags]::NonPublic)
        $stamp = [Activator]::CreateInstance($stampType,[object[]]@('','choice','snapshot','',0))
        $prior = $cache.Add($stamp)
        $cli.GetField('reviewedTailId',$flags).SetValue($null,$prior)
        $confirm = Get-PageControl ConfirmRemaining
        $button = Get-PageControl StartRemaining
        foreach ($choice in $true,$false,$true) {
            $confirm.IsChecked = $choice
            if ($button.IsEnabled -ne $choice) { throw 'Confirmation and button disagree.' }
        }
        $spanField=$cli.GetField('previewDates',$flags)
        $expire=$cli.GetMethod('ExpireDayPreview',$flags)
        $span=[Activator]::CreateInstance($spanField.FieldType,[object[]]@($nextDay.AddHours(-1),$nextDay))
        $spanField.SetValue($null,$span)
        (Get-PageControl PreviewResult).Text='Old receipt'
        if ($expire.Invoke($null,@($nextDay.AddTicks(-1))) -or !$button.IsEnabled) {
            throw 'The last tick of the old game day must remain usable.'
        }
        if (!$expire.Invoke($null,@($nextDay)) -or $button.IsEnabled -or $confirm.IsChecked -or $cache.Read($prior) -or
            (Get-PageControl PreviewResult).Text.Contains('Old receipt') -or
            !(Get-PageControl PreviewTime).Text.Contains('游戏日已改变') -or $null -ne $pending.Take('test',$true)) {
            throw 'A confirmation, submission ID or stale receipt survived a game day change.'
        }
        if ($expire.Invoke($null,@($nextDay.AddMilliseconds(-1)))) { throw 'The old review came back after a clock rollback.' }
        Write-Output 'Changing game day removed the receipt, confirmation, cached ID and pending continuation.'
        $pending = $reviewType.GetMethod('FromPlan').Invoke($null,[object[]]@($model,'test'))
        $cli.GetField('reviewedTail',$flags).SetValue($null,$pending)
        $prior = $cache.Add($stamp)
        $cli.GetField('reviewedTailId',$flags).SetValue($null,$prior)
        $confirm.IsChecked=$true
        if (!$button.IsEnabled) { throw 'Unable to confirm a new preview after a reset.' }
        $event = $view.GetType().GetEvent('Unloaded')
        $handler = [Delegate]::CreateDelegate($event.EventHandlerType,$cli.GetMethod('PageUnloaded',$flags))
        $event.AddEventHandler($view,$handler)
        $view.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.FrameworkElement]::UnloadedEvent))
        if ($readLabel.Invoke($null,@()) -or (Get-PageControl McpDetails).Visibility -ne 'Collapsed' -or (Get-PageControl McpResult).Text -or
            (Get-PageControl CopyMcpTest).Visibility -ne 'Collapsed') { throw 'Old local checks survived navigation.' }
        if ($button.IsEnabled -or $confirm.IsChecked -or (Get-PageControl PreviewBody).Visibility -ne 'Collapsed' -or
            (Get-PageControl PreviewOptions).Visibility -ne 'Visible' -or $null -ne $pending.Take('test',$true)) {
            throw 'A reviewed action survived navigation.'
        }
        if ($cache.Read($prior)) { throw 'The remaining-profile preview survived navigation.' }
        $scope = Get-PageControl PreviewScope
        $protect = Get-PageControl PreviewProtected
        $confirm = Get-PageControl ConfirmProtected
        $button = Get-PageControl StartProtected
        foreach ($change in 'scope','protection','leave') {
            $scope.SelectedIndex = 0
            $protect.IsChecked = $true
            $ticket = $cache.Add($stamp)
            $request = [Text.Json.Nodes.JsonNode]::Parse('{"scope":"current","preserve_inventory":true,"plan_id":"' + $ticket + '"}')
            $cli.GetField('reviewedProtected',$flags).SetValue($null,$request)
            (Get-PageControl PreviewBody).Visibility='Visible'
            (Get-PageControl ProtectedActions).Visibility='Visible'
            foreach ($choice in $true,$false,$true) {
                $confirm.IsChecked = $choice
                if ($button.IsEnabled -ne $choice) { throw 'Protected confirmation and button disagree.' }
            }
            if ($change -eq 'scope') { $scope.SelectedIndex = 1 }
            if ($change -eq 'protection') { $protect.IsChecked = $false }
            if ($change -eq 'leave') { $view.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.FrameworkElement]::UnloadedEvent)) }
            if ($button.IsEnabled -or $confirm.IsChecked -or $cache.Read($ticket) -or
                (Get-PageControl PreviewBody).Visibility -ne 'Collapsed') { throw "Stale confirmation after $change." }
        }
        $scope.SelectedIndex=2
        if ((Get-PageControl ProfilePicker).Visibility -ne 'Collapsed' -or !(Get-PageControl Preview).IsEnabled) {
            throw 'Listing all saved profiles must remain available without an explicit selection.'
        }
        $scope.SelectedIndex=3
        $protect.IsChecked=$true
        $names=[string[]]@('Early_01','晚班 / B',('Very long profile ' * 10).Trim(),"A`nB")
        $cli.GetMethod('BindProfileNames',$flags).Invoke($null,[object[]](,$names))
        $list=Get-PageControl ProfileChoices
        $selection=$cli.GetField('profileOrder',$flags).GetValue($null)
        if ($list.Items.Count -ne 3 -or $selection.Count -ne 0 -or (Get-PageControl Preview).IsEnabled -or
            (Get-PageControl ProfilePicker).Visibility -ne 'Visible' -or !(Get-PageControl ProfileHint).Text.Contains('无法完整显示')) {
            throw 'The picker must start empty and exclude unsafe names.'
        }
        $picker=$normal+@('ProfileCount','ProfileChoices','ProfileHint','ClearProfiles','ReloadProfiles')
        foreach ($width in 720,872,1152) { Assert-Layout $width $picker }
        function Get-PickerOption([int]$Index) {
            $container=$list.ItemContainerGenerator.ContainerFromIndex($Index)
            $control=[Windows.Media.VisualTreeHelper]::GetChild($container,0)
            if ($control -isnot [Windows.Controls.CheckBox]) { throw 'The profile option is missing.' }
            return $control
        }
        function Select-PickerOption([int]$Index) {
            $peer=[Windows.Automation.Peers.CheckBoxAutomationPeer]::new((Get-PickerOption $Index))
            $peer.GetPattern([Windows.Automation.Peers.PatternInterface]::Toggle).Toggle()
            $view.UpdateLayout()
        }
        Select-PickerOption 1
        Select-PickerOption 0
        if (!$selection.Matches([string[]]@('晚班 / B','Early_01')) -or !(Get-PageControl Preview).IsEnabled -or
            !(Get-PageControl ProfileCount).Text.Contains('晚班 / B → Early_01') -or
            [Windows.Automation.AutomationProperties]::GetAutomationId((Get-PickerOption 1)) -cne 'ProfileChoice-晚班 / B' -or
            (Get-PickerOption 1).Content.Text -cne '1 · 晚班 / B' -or (Get-PickerOption 0).Content.Text -cne '2 · Early_01') {
            throw 'The visible order must match checkbox order exactly.'
        }
        $ticket=$cache.Add($stamp)
        $request=[Text.Json.Nodes.JsonNode]::Parse('{"scope":"profiles","profiles":["晚班 / B","Early_01"],"preserve_inventory":true,"plan_id":"'+$ticket+'"}')
        $cli.GetField('reviewedProtected',$flags).SetValue($null,$request)
        (Get-PageControl PreviewBody).Visibility='Visible'
        (Get-PageControl ProtectedActions).Visibility='Visible'
        $button.Content='运行所选 2 份配置'
        $confirm.IsChecked=$true
        if (!$button.IsEnabled -or $button.IsDefault) { throw 'Explicit review must precede a manual start.' }
        foreach ($width in 720,872,1152) { Assert-Layout $width ($picker+@('PreviewResult','ProtectedNote','ConfirmProtected','StartProtected')) }
        Select-PickerOption 1
        Select-PickerOption 1
        if (!$selection.Matches([string[]]@('Early_01','晚班 / B')) -or $button.IsEnabled -or
            !(Get-PageControl ProfileCount).Text.Contains('Early_01 → 晚班 / B') -or
            $confirm.IsChecked -or $cache.Read($ticket) -or (Get-PageControl PreviewBody).Visibility -ne 'Collapsed') {
            throw 'Changing only the order left a stale confirmation.'
        }
        Select-PickerOption 2
        if (!(Get-PageControl ProfileCount).Text.Contains('预览可查看完整顺序')) { throw 'Long selection summary was not bounded.' }
        foreach ($width in 720,872,1152) { Assert-Layout $width $picker }
        $view.RaiseEvent([Windows.RoutedEventArgs]::new([Windows.FrameworkElement]::UnloadedEvent))
        if ($selection.Count -or (Get-PageControl Preview).IsEnabled -or (Get-PickerOption 1).IsChecked) {
            throw 'Leaving the tab kept the selection.'
        }
        $scope.SelectedIndex=0
        if ((Get-PageControl ProfilePicker).Visibility -ne 'Collapsed' -or !(Get-PageControl Preview).IsEnabled) {
            throw 'Returning to current account left the picker open.'
        }
        'WPF profile picker kept click order, invalidated stale confirmations and cleared on navigation.'
        if ($isolated.GetFileSystemInfos().Count) { throw 'Layout test should not write state.' }
        'Confirmation followed the checkbox. Unloading the page invalidated the review. No tasks submitted.'
        $access = Get-PageControl Access
        $peer = [Windows.Automation.Peers.CheckBoxAutomationPeer]::new($access)
        $provider = $peer.GetPattern([Windows.Automation.Peers.PatternInterface]::Toggle)
        $saved = $cli.GetMethod('AccessEnabled',$flags)
        $accessFile = Join-Path $isolated.FullName 'mcp-access.json'
        foreach ($value in $false,$true) {
            $provider.Toggle()
            if (!$value) {
                $line.SetValue($null,'stale result')
                $copyPrompt.Invoke($null,@())
                if ($readLabel.Invoke($null,@())) { throw 'A stale check was reused with access disabled.' }
            }
            if ($access.IsChecked -ne $value -or $allowed.GetValue($null) -ne $value -or
                $saved.Invoke($null,@()) -ne $value) { throw 'Access UI, running host and saved permission differ.' }
        }
        $busy = [IO.File]::Open($accessFile,'Open','Read','Read')
        try {
            $provider.Toggle()
            if ($access.IsChecked -or $allowed.GetValue($null) -or !(Get-PageControl Message).Text.Contains('未能保存')) {
                throw 'Failed save did not disable the current session.'
            }
            $provider.Toggle()
            if ($access.IsChecked -or $allowed.GetValue($null) -or !(Get-PageControl Message).Text.Contains('仍处于关闭')) {
                throw 'An unsaved grant must stay off.'
            }
        } finally { $busy.Dispose() }
        $provider.Toggle()
        if (!$allowed.GetValue($null) -or !$saved.Invoke($null,@())) { throw 'Permission did not recover after unlock.' }
        [IO.File]::Delete($accessFile)
        [IO.File]::Delete((Join-Path $isolated.FullName 'host-access-error.txt'))
        if ($isolated.GetFileSystemInfos().Count) { throw 'Unexpected state after the access test.' }
        'WPF automation, restart preference, failed revocation save and failed grant checked.'
    } finally {
        $env:MAA_BRIDGE_DIR = $oldDir
        if (!$isolated.GetFileSystemInfos().Count) { $isolated.Delete($false) }
    }
}
