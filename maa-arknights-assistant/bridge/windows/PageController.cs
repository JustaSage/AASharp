// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only

namespace AASharp;

internal static partial class Cli
{
    static string pageMessage="";
    static string previewRun="";
    static string displayedStopId="";
    static RemainingReview? reviewedTail;
    static string reviewedTailId="";
    static Obj? reviewedProtected;
    static ServiceDay.Interval? previewDates;
    static SelectionOrder profileOrder=new([]);
    static int previewGeneration;
    static bool startingReviewed;
    static bool inspecting;
    static bool checkingMcp;
    static int mcpRevision;
    static string checkedMcp="";

    static async Task UpdatePage()
    {
        while (!Environment.HasShutdownStarted)
        {
            try
            {
                await CheckGuideProgress();
                bool visible=(bool)await StartupHook.OnUi(()=>{
                    WatchResources();
                    BindAnnouncements();
                    bool shown=Property(hostPage!,"IsVisible") is true;
                    if (!shown && (reviewedTail!=null || reviewedProtected!=null || profileOrder.Count>0 || TodayOpen))
                        PageUnloaded(hostPage!,EventArgs.Empty);
                    return shown;
                });
                if (visible)
                {
                    Obj? job;
                    try { job=Current(); }
                    catch (Exception ex) when (DiagnosticReadError(ex)) { job=null; }
                    await StartupHook.OnUi(()=>{
                        if (job!=null) RenderPage(job);
                        else if (TodayOpen) TodayUnavailable();
                        return true;
                    });
                }
            }
            catch (Exception) { /* A closing WPF dispatcher no longer accepts UI work. */ }
            await Task.Delay(1000);
        }
    }
    static void RenderTimers()
    {
        try
        {
            var local=DateTime.Now;
            var plan=DescribeSchedule(Gui.ReadTimers(),local,"unchecked");
            if (plan["next"] is not Obj next)
            {
                if (Int(plan,"enabled_count")==0)
                {
                    SetElement("NextTimer","Text","还没有启用定时任务");
                    SetElement("TimerNote","Text","可在 MAA 的「设置」中设定执行时间和唤醒方式。");
                    return;
                }
                SetElement("NextTimer","Text",$"已启用 {Int(plan,"enabled_count")} 项  ·  暂无可预告的下一次开始时间");
                SetElement("TimerNote","Text",Flag(plan,"clock_behind")
                    ? $"时间已回拨。当前进程要等到 {Str(plan,"last_timer_minute").Replace('T',' ')} 之后才会检查新的定时。"
                    : plan["warnings"]!.AsArray().Any(w=>Str(w,"code")=="CLOCK_VISITED")
                        ? "本分钟已到。请在「过去 24 小时」核对实际执行情况。"
                        : "请在「未来 24 小时」查看本地时间与定时设置。");
                return;
            }
            string When(string field)
            {
                var date=DateTime.ParseExact(Str(next,field),ClockFormat,CultureInfo.InvariantCulture);
                string day=date.Date==local.Date?"今天":date.Date>local.Date?"明天":"昨天";
                return day+date.ToString(" HH:mm",CultureInfo.InvariantCulture);
            }
            SetElement("NextTimer","Text",$"{When("start_at")}  ·  {Str(next,"profile")}  ·  已启用 {Int(plan,"enabled_count")} 项");
            var notes=new List<string> { !Flag(plan,"wake_enabled") ? "未开启定时唤醒，请保持 MAA 运行" :
                Str(next,"wake_clock")=="missing" ? "本机时钟将跳过唤醒时间，请保持 MAA 运行" : $"计划在{When("wake_at")} 唤醒" };
            if (next["switch_at"]!=null) notes.Add(Str(next,"switch_clock") switch {
                "missing" or "behind"=>"切换时刻可能被跳过，请核对当前配置",
                "visited"=>"已到切换时刻，请核对当前配置",
                _=>$"计划在{When("switch_at")} 切换配置"
            });
            var warnings=plan["warnings"]!.AsArray();
            if (Flag(plan,"clock_behind")) notes.Add("本机时间已回拨，请核对定时明细");
            else if (warnings.Any(w=>Str(w,"code") is "CLOCK_MISSING" or "CLOCK_AMBIGUOUS"))
                notes.Add("本地时间会跳过或重复，请核对明细");
            if (warnings.Any(w=>Str(w,"code") is "DUPLICATE_TIME" or "PROFILE_TIME_COLLISION" or "START_PREEMPTED"))
                notes.Add("定时可能冲突，请查看明细");
            if (warnings.Any(w=>Str(w,"code") is "PROFILE_MISMATCH_RISK" or "PROFILE_MISMATCH_SKIP" or "PROFILE_MISSING"))
                notes.Add("执行时配置可能不符");
            if (next["reset_window"] is Obj risk) notes.Add(ResetAdvice(risk,true));
            else if (warnings.Any(w=>Str(w,"code")=="GAME_RESET_WINDOW"))
                notes.Add("有定时可能遇到游戏闪断，请看「未来 24 小时」");
            if (Flag(plan,"forced")) notes.Add("强制定时可能中断当前任务");
            SetElement("TimerNote","Text",string.Join("。",notes)+"。");
        }
        catch
        {
            SetElement("NextTimer","Text","暂时无法读取定时设置");
            SetElement("TimerNote","Text","请在 MAA 的「设置」中查看。");
        }
    }
    static void RenderPage(Obj job)
    {
        if (TodayOpen)
        {
            string client="";
            if (receiptPeriod==ReceiptPeriod.GameDay)
            {
                // Read the active profile on MAA's dispatcher. A failed read
                // must not leave the previous profile's clock on the screen.
                try { client=Gui.Client; }
                catch { }
            }
            _=FollowToday(job,DateTimeOffset.UtcNow,TimeZoneInfo.Local,client);
        }
        ExpireMcpLabel();
        var state=Str(job,"state");
        bool active=ActiveStates.Contains(state);
        bool nativeBusy=!active && Gui.HasNativeTask;
        if (active && StopRequested(job)) state="stopping";
        string status=state switch {
            "queued" or "preparing"=>"正在准备","scanning" or "syncing"=>"正在核对账号",
            "switch"=>"正在切换账号","task" or "remaining" or "daily"=>"任务执行中",
            "completed"=>"上次任务已完成","failed"=>"上次任务失败，请在主页核对日志",
            "needs_attention"=>"需要确认上次执行结果","stopping"=>"正在停止","stopped"=>"已停止",_=>"空闲" };
        var report=DescribeProgress(job,PageReceiptNames);
        if (state=="preparing" && report?["handoff"] is Obj pending)
            status=Str(pending,"state")=="waiting" ?
                Str(pending,"phase")=="restore_profile"?"等待恢复初始配置":"等待切换配置" : "需要核对配置切换";
        if (state=="completed" && UnconfirmedRun(report)) status="需要确认上次执行结果";
        if (CheckStartingProfile(report)) status="队列已完成，请核对 MAA 配置";
        if (active && Int(job,"total")>0 && Int(job,"index")>0)
            status+=$"  ·  {(report?["rotation"]!=null?"本次接续 ":"")}{Int(job,"index")} / {Int(job,"total")}";
        if (nativeBusy) status="MAA 正在执行任务，请在主页查看";
        SetElement("Progress","Text",status);
        var detail=nativeBusy ? "" : ProgressText(report,true);
        SetElement("RunDetails","Text",detail);
        SetVisibility(Element("RunDetails"),detail!="");
        previewRun=Flag(report,"can_preview_remaining") && !nativeBusy ? Str(job,"id") : "";
        ExpireDayPreview(DateTimeOffset.UtcNow);
        if (reviewedTail!=null && (reviewedTail.Source!=previewRun || SettingUp || inspecting ||
            PageReviews.Read(reviewedTailId)?.Revision!=QueueRevision))
        {
            ClearPreviewActions();
            SetElement("PreviewTime","Text","现场已变化，请重新预览。");
        }
        if (reviewedProtected!=null && (active || nativeBusy || SettingUp || inspecting ||
            PageReviews.Read(Str(reviewedProtected,"plan_id")) is not {} cached ||
            cached.LastRun!=Str(job,"id") || cached.Revision!=QueueRevision))
        {
            ClearPreviewActions();
            SetElement("PreviewTime","Text","预览已过期或当前任务已变化，请重新预览。");
        }
        SetVisibility(Element("PreviewRemaining"),previewRun!="");
        RenderTimers();
        displayedStopId=active && state!="stopping" && RunId(Str(job,"id")) ? Str(job,"id") : "";
        SetElement("Stop","IsEnabled",displayedStopId!="");
        SetElement("Health","Text",AllowMcp?"已在 MAA 中运行":"MCP 控制已关闭");
        SetElement("Verify","IsEnabled",!active && !nativeBusy && !SettingUp && !inspecting);
        SetElement("Setup","IsEnabled",!active && !nativeBusy && !SettingUp && !inspecting);
        Obj? setup;
        lock(OperationGate) setup=SetupStatus;
        SetElement("Setup","Content",Str(setup,"next_action")=="resume"?"继续准备":"准备环境");
        SetElement("Connection","Text",SettingUp?"正在准备，可切换到其他页面。":inspecting?"正在核对游戏画面…":
            Str(setup,"state")=="verified"?"已确认游戏主界面。":"检查当前设备和游戏画面。");
        SetElement("Message","Text",pageMessage!=""?pageMessage:Str(setup,"message"));
    }

    static void SetVisibility(object element,bool show)
    {
        var visibility=Property(element,"Visibility")!;
        string desired=show ? "Visible" : "Collapsed";
        if (visibility.ToString()!=desired) SetProperty(element,"Visibility",Enum.Parse(visibility.GetType(),desired));
    }

    static void ClearPreviewActions()
    {
        previewDates=null;
        reviewedTail?.Cancel();
        reviewedTail=null;
        if (reviewedTailId!="") PageReviews.Take(reviewedTailId);
        reviewedTailId="";
        if (reviewedProtected!=null) PageReviews.Take(Str(reviewedProtected,"plan_id"));
        reviewedProtected=null;
        SetElement("ConfirmProtected","IsChecked",false);
        SetElement("StartProtected","IsEnabled",false);
        SetVisibility(Element("ProtectedActions"),false);
        SetElement("ConfirmRemaining","IsChecked",false);
        SetElement("StartRemaining","IsEnabled",false);
        SetVisibility(Element("RemainingActions"),false);
        SetVisibility(Element("PreviewOptions"),true);
        SetVisibility(Element("ProfilePicker"),PickingProfiles);
        SetElement("PreviewHint","Text",PickingProfiles ? "按勾选顺序预览，保护仓库时可确认运行。" :
            SelectedScope()=="profiles" ? "仅供检查。要运行，请选「按顺序选配置」。" : "查看任务与消耗，不切号、不执行。");
    }

    static bool ExpireDayPreview(DateTimeOffset now)
    {
        if (previewDates==null || previewDates.Contains(now)) return false;
        ClearPreviewActions();
        SetElement("PreviewTime","Text","游戏日已改变，请重新预览。");
        SetElement("PreviewResult","Text","已清除上个游戏日的回执和确认。请按当前游戏日核对任务。");
        return true;
    }

    static bool PageReviewCurrent(string id)=>PageReviews.Read(id) is {} stamp &&
        stamp.Revision==QueueRevision && stamp.SameDay(DateTimeOffset.UtcNow);

    static void PageUnloaded(object sender,EventArgs _)
    {
        if (!ReferenceEquals(sender,hostPage)) return;
        ClearMcpCheck();
        CloseToday();
        profileOrder.Clear();
        previewGeneration++;
        ClearPreviewActions();
        SetVisibility(Element("PreviewBody"),false);
    }

    static void ConfirmRemainingChanged(object? sender,EventArgs _) =>
        SetElement("StartRemaining","IsEnabled",reviewedTail?.Source==previewRun &&
            PageReviewCurrent(reviewedTailId) &&
            sender!=null && Property(sender,"IsChecked") is true && !startingReviewed && !SettingUp && !inspecting);

    static void AccessChanged(object? sender,EventArgs _)
    {
        if (sender==null) return;
        bool enabled=Property(sender,"IsChecked") is true;
        if (enabled==AllowMcp) return;
        ClearMcpCheck();
        if (!enabled) reviewTarget=null;
        try
        {
            SaveAccess(enabled);
            pageMessage=AllowMcp?"已允许本机助手控制 MAA。":"已关闭新的控制请求，重启后仍生效。正在执行的任务不受影响。";
        }
        catch (Exception ex)
        {
            // SaveAccess revokes before saving and grants only after saving.
            // Reflect the actual permission even if the settings file is busy.
            SetElement("Access","IsChecked",AllowMcp);
            pageMessage=enabled?"未能保存设置，本机控制仍处于关闭状态。":"本次已关闭控制。设置未能保存，重启后请重新核对。";
            HostError("access",ex);
        }
        SetElement("Health","Text",AllowMcp?"已在 MAA 中运行":"MCP 控制已关闭");
        SetElement("Message","Text",pageMessage);
    }

    static void BindPageChoices()
    {
        void Bind(string name,string kind,EventHandler handler)
        {
            var control=Element(name);
            var change=control.GetType().GetEvent(kind)!;
            change.AddEventHandler(control,Delegate.CreateDelegate(change.EventHandlerType!,handler.Method));
        }
        Bind("PreviewScope","SelectionChanged",PreviewChoiceChanged);
        foreach (var kind in new[]{"Checked","Unchecked"})
        {
            // Automation peers may toggle a WPF CheckBox without raising Click.
            // Bind after the initial values have been loaded from disk.
            Bind("Access",kind,AccessChanged);
            Bind("ConfirmRemaining",kind,ConfirmRemainingChanged);
            Bind("PreviewProtected",kind,PreviewChoiceChanged);
            Bind("ConfirmProtected",kind,ConfirmProtectedChanged);
        }
    }

    static void PreviewChoiceChanged(object? sender,EventArgs _)
    {
        if (startingReviewed || reviewedTail!=null) return;
        previewGeneration++;
        ClearPreviewActions();
        SetVisibility(Element("PreviewBody"),false);
        SetElement("PreviewResult","Text","");
        if (ReferenceEquals(sender,Element("PreviewScope")))
        {
            if (PickingProfiles) ReloadProfileNames();
            else BindProfileNames([]);
        }
    }

    static bool PickingProfiles=>Property(Element("PreviewScope"),"SelectedIndex") is 3;

    static string[] PageReceiptNames()
    {
        // The configuration factory can be unavailable during startup or restart.
        // Stay on the dispatcher and render numbered receipts in that case.
        try { return Gui.ProfileNames(); }
        catch (Exception) { return []; }
    }

    // ConfigKeys is read on the WPF dispatcher. Reading this picker never
    // inspects account selectors or changes the active MAA configuration.
    static void ReloadProfileNames()
    {
        try { BindProfileNames(Gui.ProfileNames()); }
        catch (Exception)
        {
            BindProfileNames([]);
            SetElement("ProfileHint","Text","暂时无法核对配置名单，请稍后重新读取。");
        }
    }

    static void BindProfileNames(string[] names)
    {
        var next=new SelectionOrder(names.Where(DisplayableProfile));
        profileOrder.Changed-=ProfileOrderChanged;
        profileOrder=next;
        SetElement("ProfileChoices","ItemsSource",next.Options);
        next.Changed+=ProfileOrderChanged;
        string hint=names.Length==0 ? "请先在 MAA 中创建配置。" : "取消勾选再选，可移到末尾。离开本页后清空选择。";
        if (names.Length!=next.Options.Count) hint+=" 有配置名无法完整显示，请在 MAA 中核对。";
        SetElement("ProfileHint","Text",hint);
        ProfileCountChanged();
    }

    static void ProfileOrderChanged(object? sender,EventArgs _)
    {
        if (!ReferenceEquals(sender,profileOrder)) return;
        PreviewChoiceChanged(sender,EventArgs.Empty);
        ProfileCountChanged();
    }

    static void ProfileCountChanged()
    {
        int count=profileOrder.Count;
        string order=string.Join(" → ",profileOrder.Snapshot());
        if (order.Length>64) order="按编号执行，预览可查看完整顺序";
        SetElement("ProfileCount","Text",count==0 ? "按顺序勾选本次配置" : $"已选 {count} 份 · {order}");
        SetElement("ClearProfiles","IsEnabled",count>0);
        SetElement("Preview","IsEnabled",!startingReviewed && (!PickingProfiles || count>0));
    }

    static string SelectedScope() => Property(Element("PreviewScope"),"SelectedIndex") switch {
        0=>"current", 1=>"all", 2 or 3=>"profiles", _=>""
    };

    static bool SelectionMatches(Obj request)=>Str(request,"scope")!="profiles" ||
        PickingProfiles && profileOrder.Count>0 && profileOrder.Matches(ReviewValues(request["profiles"]));

    static bool CanStartProtected() => reviewedProtected!=null && !startingReviewed && !SettingUp && !inspecting &&
        Property(Element("ConfirmProtected"),"IsChecked") is true &&
        Property(Element("PreviewProtected"),"IsChecked") is true &&
        SelectedScope()==Str(reviewedProtected,"scope") && SelectionMatches(reviewedProtected) &&
        PageReviewCurrent(Str(reviewedProtected,"plan_id"));

    static void ConfirmProtectedChanged(object? sender,EventArgs _) =>
        SetElement("StartProtected","IsEnabled",CanStartProtected());

    static void EnablePreview(bool enabled)
    {
        foreach (string control in new[]{"PreviewRemaining","PreviewScope","PreviewProtected","ProfilePicker","DismissPreview"})
            SetElement(control,"IsEnabled",enabled);
        SetElement("Preview","IsEnabled",enabled && (!PickingProfiles || profileOrder.Count>0));
    }

    static async Task StartReviewed(bool protect)
    {
        if (startingReviewed || (protect ? reviewedProtected==null : reviewedTail==null)) return;
        if (ExpireDayPreview(DateTimeOffset.UtcNow)) return;
        var selected=protect ? (CanStartProtected() ? reviewedProtected : null) :
            reviewedTail!.Take(previewRun,Property(Element("ConfirmRemaining"),"IsChecked") is true);
        if (selected!=null)
        {
            if (protect) reviewedProtected=null;
            else
            {
                selected["plan_id"]=reviewedTailId;
                reviewedTailId="";
            }
        }
        ClearPreviewActions();
        if (selected==null || SettingUp || inspecting || Gui.HasNativeTask || Property(hostPage!,"IsVisible") is not true)
        {
            if (selected!=null) PageReviews.Take(Str(selected,"plan_id"));
            SetElement("PreviewTime","Text","当前无法开始，请重新预览。");
            return;
        }
        startingReviewed=true;
        EnablePreview(false);
        try
        {
            SetElement("PreviewTime","Text",protect?"正在复核本次保护设置和任务…":"正在复核配置和上次回执…");
            // Always enter the same locked, single-submission path as MCP.
            var result=await Task.Run(()=>SubmitPageSelection(selected));
            if (Flag(result,"ok"))
            {
                profileOrder.Clear();
                SetVisibility(Element("PreviewBody"),false);
                SetElement("PreviewResult","Text","");
            }
            else
            {
                string message=Str(result,"code")=="PLAN_EXPIRED" ? "预览已失效，请先核对当前任务。" :
                    Str(result,"message",Str(result,"error","未确认提交结果，请先核对当前任务。"));
                if (Str(result,"reason")=="game_day_changed") SetElement("PreviewResult","Text","");
                SetElement("PreviewTime","Text",message);
            }
        }
        finally { startingReviewed=false; EnablePreview(true); }
    }

    static async Task ShowPlanPreview(string? remainingFrom=null)
    {
        if (startingReviewed) return;
        int generation=++previewGeneration;
        ClearPreviewActions();
        var scope=SelectedScope();
        Require(scope!="","未选择预览范围");
        var request=new Obj { ["scope"]=scope };
        if (remainingFrom==null && PickingProfiles)
        {
            if (profileOrder.Count==0) return;
            request["profiles"]=AccountStrings(profileOrder.Snapshot());
        }
        if (Property(Element("PreviewProtected"),"IsChecked") is true) request["preserve_inventory"]=true;
        if (remainingFrom!=null) request=new Obj { ["remaining_from"]=remainingFrom };
        EnablePreview(false);
        try
        {
            SetVisibility(Element("PreviewBody"),true);
            SetElement("PreviewTime","Text","正在读取 MAA 队列…");
            SetElement("PreviewResult","Text","");
            // The bridge needs a free dispatcher to read the current snapshots.
            bool local=remainingFrom!=null || ((scope!="profiles" || PickingProfiles) && Flag(request,"preserve_inventory"));
            var result=await Task.Run(()=>{
                try { return local ? PreviewOnHost(request,PageReviews) : Invoke("plan",request); }
                catch (Exception ex) { return Failure(ex); }
            });
            if (generation!=previewGeneration)
            {
                if (local) PageReviews.Take(Str(result["start_request"],"plan_id"));
                return;
            }
            previewDates=GameClock.PreviewWindow(result["review"] as Obj);
            if (ExpireDayPreview(DateTimeOffset.UtcNow))
            {
                if (local) PageReviews.Take(Str(result["start_request"],"plan_id"));
                return;
            }
            string text=result["review"] is Obj ? ReviewText(result,true) :
                Str(result,"message",Str(result,"error","本次无法读取任务，请在 MAA 中检查配置。"));
            SetElement("PreviewResult","Text",text);
            SetElement("PreviewTime","Text",DateTime.Now.ToString("HH:mm:ss")+"  ·  更改选项或任务后请重新预览");
            if (local && !SettingUp && !inspecting && !Gui.HasNativeTask &&
                Property(hostPage!,"IsVisible") is true && ProtectedSelection(result) is {} choice && SelectionMatches(choice))
            {
                reviewedProtected=choice;
                SetElement("ProtectedNote","Text",scope switch {
                    "profiles"=>"按预览顺序切换配置，MAA 重启后接续。每份配置都可能消耗现有理智。",
                    "all"=>"将核对并同步全部已登录账号，逐号执行。每个账号都可能消耗现有理智。",
                    _=>"仅在当前游戏账号上执行，可能消耗现有理智。本次保护设置不会写入 MAA。"
                });
                SetElement("StartProtected","Content",scope switch {
                    "profiles"=>$"运行所选 {profileOrder.Count} 份配置","all"=>"运行全部已登录账号",_=>"运行当前账号"
                });
                SetVisibility(Element("ProtectedActions"),true);
            }
            if (remainingFrom!=null && result["review"] is Obj review)
            {
                SetVisibility(Element("PreviewOptions"),false);
                SetVisibility(Element("ProfilePicker"),false);
                SetElement("PreviewHint","Text",Flag(review,"preserve_inventory")
                    ? "沿用上次任务设置，已开启保护仓库。" : "沿用上次任务设置，未开启保护仓库。");
                bool identified=review["items"] is Arr rows && rows.All(row=>IsPrintable(Str(row,"profile")));
                string tailId=Str(result["start_request"],"plan_id");
                if (identified && PageReviewCurrent(tailId) &&
                    remainingFrom==previewRun && !SettingUp && !inspecting && !Gui.HasNativeTask &&
                    Property(hostPage!,"IsVisible") is true && RemainingReview.FromPlan(result,remainingFrom) is {} pending)
                {
                    reviewedTail=pending;
                    reviewedTailId=tailId;
                    SetElement("StartRemaining","Content",$"继续 {pending.Count} 份配置");
                    SetVisibility(Element("RemainingActions"),true);
                }
                else if (!identified)
                    SetElement("PreviewTime","Text","有配置名无法完整显示，请先在 MAA 核对。");
                else if (Str(review,"state")=="needs_approval")
                    SetElement("PreviewTime","Text","需要重新授权资源，请通过助手逐项核对。未执行任务。");
            }
        }
        finally { EnablePreview(true); }
    }

    static bool viewingHistory;
    static bool TodayOpen=>Property(Element("TodayBody"),"Visibility")?.ToString()=="Visible";
    static ReceiptPeriod receiptPeriod;
    static (string Client,DateOnly Date)? displayedGameDay;
    readonly record struct TodayVersion(DateOnly Date,TimeSpan Offset,string Zone,string Run,int Count,string State,
        long? RollingMinute,long TimerRevision,string? Client);
    readonly record struct TodayInput(Obj Job,DateTimeOffset Now,TimeZoneInfo Zone,ReceiptPeriod Period,GameClock? Clock);
    static readonly LatestSnapshot<TodayVersion,TodayInput> TodayReads=new();

    static void CloseToday()
    {
        TodayReads.Reset();
        receiptPeriod=ReceiptPeriod.Today;
        displayedGameDay=null;
        SetVisibility(Element("TodayBody"),false);
        SetElement("Today","Content","今日回执");
        SetElement("TodayResult","Text","");
    }

    static void ShowToday(bool refresh)
    {
        if (!refresh && TodayOpen) { CloseToday(); return; }
        if (refresh && !TodayOpen) return;
        TodayReads.Reset(); // The click's regular RenderPage call supplies the snapshot.
        SetElement("Today","Content","收起回执");
        bool recent=receiptPeriod==ReceiptPeriod.Recent, game=receiptPeriod==ReceiptPeriod.GameDay;
        SetElement("TodayRange","Content",recent?"只看今日 AA#":"合看近 24 小时");
        SetElement("TodayGame","Content",game?"只看今日 AA#":"按游戏日看");
        const string todayHint="回到今天零点以来的 AA# 回执。";
        SetElement("TodayRange","ToolTip",recent?todayHint:"合看近 24 小时 AA# 与 MAA 定时的完成回执。");
        SetElement("TodayGame","ToolTip",game?todayHint:"按当前配置的服务器时间 04:00 换日，合看两种来源。仅按时间筛选。");
        SetElement("TodayRefresh","IsEnabled",false);
        SetElement("TodayResult","Text",game?"正在核对本次游戏刷新后的回执…":
            recent?"正在核对近 24 小时的完成回执…":"正在核对今天收到的完成回执…");
        SetVisibility(Element("TodayBody"),true);
    }

    static void ChangeReceiptPeriod(string button)
    {
        if (!TodayOpen) return;
        var selected=button=="TodayGame" ? ReceiptPeriod.GameDay : ReceiptPeriod.Recent;
        receiptPeriod=receiptPeriod==selected ? ReceiptPeriod.Today : selected;
        displayedGameDay=null;
        ShowToday(true);
    }

    static void TodayUnavailable()
    {
        TodayReads.Reset();
        SetElement("TodayResult","Text","暂时无法读取回执，请稍后刷新。");
        SetElement("TodayRefresh","IsEnabled",true);
    }

    // The existing page observer already has the job. Ignore unrelated status
    // changes, and resolve profile names only when the displayed evidence changes.
    static async Task FollowToday(Obj job,DateTimeOffset now,TimeZoneInfo zone,string client)
    {
        if (!TodayOpen) return;
        GameClock? clock=null;
        if (receiptPeriod==ReceiptPeriod.GameDay)
        {
            clock=GameClock.For(client,now);
            if (clock==null)
            {
                TodayReads.Reset();
                displayedGameDay=null;
                SetElement("TodayResult","Text","无法确定当前配置的服务器，请检查 MAA 的客户端设置，或合看近 24 小时。");
                SetElement("TodayRefresh","IsEnabled",true);
                return;
            }
            var reference=(clock.Client,clock.Day.Date);
            if (displayedGameDay!=reference)
            {
                displayedGameDay=reference;
                SetElement("TodayResult","Text","正在核对本次游戏刷新后的回执…");
            }
        }
        var local=TimeZoneInfo.ConvertTime(now,zone);
        string state=Str(job,"state");
        // A rolling interval can lose entries without a queue notification.
        // Both combined ranges also refresh on native timer callbacks.
        bool combined=receiptPeriod!=ReceiptPeriod.Today;
        var key=new TodayVersion(DateOnly.FromDateTime(local.DateTime),local.Offset,zone.Id,Str(job,"id"),
            (job["completed"] as Arr)?.Count ?? 0,ActiveStates.Contains(state) ? "active" : state,
            combined ? now.ToUnixTimeSeconds()/60 : null,combined ? Interlocked.Read(ref timerRevision) : 0,clock?.Client);
        var request=TodayReads.Offer(key,new(job,now,zone,receiptPeriod,clock));
        while (request!=null)
        {
            SetElement("TodayRefresh","IsEnabled",false);
            var data=request.Input;
            string? result;
            try { result=await Task.Run(()=>ReceiptText(ReceiptView(data.Job,data.Now,data.Zone,data.Period,data.Clock),true)); }
            catch (Exception) { result=null; }
            if (TodayReads.Finish(request,out var next))
            {
                if (result==null) { TodayUnavailable(); return; }
                SetElement("TodayResult","Text",result);
                SetElement("TodayRefresh","IsEnabled",true);
            }
            request=next;
        }
    }

    static async Task ToggleTimerDetails(bool history)
    {
        var body=Element("TimerBody");
        SetElement("TimerHistory","Content","过去 24 小时");
        SetElement("TimerDetails","Content","未来 24 小时");
        if (Property(body,"Visibility")?.ToString()=="Visible" && history==viewingHistory)
        {
            SetVisibility(body,false);
            SetElement("TimerResult","Text","");
            return;
        }
        viewingHistory=history;
        SetElement("TimerHistory","IsEnabled",false);
        SetElement("TimerDetails","IsEnabled",false);
        try
        {
            SetVisibility(body,true);
            SetElement("TimerResult","Text",history ? "正在核对最近的定时记录…" : "正在核对定时与配置…");
            var result=await Task.Run(()=>Invoke("schedule",history ? new Obj { ["view"]="recent" } : new Obj()));
            var text=Flag(result,"ok") ? ScheduleText(result,true) : "无法核对定时，请检查 MAA 当前配置。";
            SetElement("TimerResult","Text",DateTime.Now.ToString("HH:mm:ss")+"  ·  "+text);
        }
        finally
        {
            SetElement("TimerDetails","IsEnabled",true);
            SetElement("TimerHistory","IsEnabled",true);
            SetElement(history?"TimerHistory":"TimerDetails","Content","收起明细");
        }
    }

    static void ClearMcpCheck()
    {
        mcpRevision++;
        connectionLabelId="";
        ConnectionLabels.Clear();
        checkedMcp="";
        SetVisibility(Element("CopyMcpTest"),false);
        SetVisibility(Element("McpDetails"),false);
        SetElement("McpResult","Text","");
    }

    static async Task ShowMcpCheck()
    {
        if (checkingMcp) return;
        ClearMcpCheck();
        int revision=mcpRevision;
        checkingMcp=true;
        try
        {
            SetElement("CheckMcp","IsEnabled",false);
            SetElement("CheckMcp","Content","检查中…");
            SetVisibility(Element("McpDetails"),true);
            SetElement("McpResult","Text","正在核对本机入口、工具清单和 MAA 状态…");
            var result=await McpCheckAsync();
            // A permission change or tab switch supersedes the observation.
            if (revision!=mcpRevision) return;
            string summary=DateTime.Now.ToString("HH:mm:ss")+"  ·  "+McpPageText(result);
            SetElement("McpResult","Text",summary);
            if (Flag(result,"ok") && AllowMcp)
            {
                checkedMcp=summary.Split('\n')[0];
                SetVisibility(Element("CopyMcpTest"),true);
            }
        }
        finally
        {
            checkingMcp=false;
            SetElement("CheckMcp","Content","检查连接");
            SetElement("CheckMcp","IsEnabled",true);
        }
    }

    static void ExpireMcpLabel()
    {
        if (connectionLabelId=="" || CurrentConnectionLabel()!=null) return;
        connectionLabelId="";
        if (checkedMcp!="") SetElement("McpResult","Text",checkedMcp+"\n窗口标记已过期。重新复制验证提示可生成新标记。");
    }

    static void CopyMcpPrompt()
    {
        if (checkedMcp=="" || !AllowMcp) return;
        try { CopyText(AssistantCheckPrompt); }
        catch (Exception)
        {
            connectionLabelId="";
            ConnectionLabels.Clear();
            SetElement("McpResult","Text",checkedMcp+"\n剪贴板不可用，未复制验证提示。");
            return;
        }
        string label=NewConnectionLabel();
        SetElement("McpResult","Text",checkedMcp+$"\n窗口标记 {label}  ·  提示已复制，请在两分钟内核对。");
    }

#if AASHARP_FIXTURE
    // Test desktops can share the user's clipboard. Capture only test writes.
    static string FixtureClipboard { get; set; }="";
    static void CopyText(string text) => FixtureClipboard=text;
#else
    static void CopyText(string text) =>
        Type.GetType("System.Windows.Clipboard, PresentationCore",true)!.GetMethod("SetText",[typeof(string)])!
            .Invoke(null,[text]);
#endif

    static async void PageClicked(object sender,EventArgs _)
    {
        try
        {
            var name=Property(sender,"Name") as string;
            pageMessage="";
            switch(name)
            {
                case "Preview":
                    await ShowPlanPreview();
                    break;
                case "ClearProfiles":
                    profileOrder.Clear();
                    break;
                case "ReloadProfiles":
                    if (PickingProfiles && !startingReviewed && reviewedTail==null)
                    {
                        PreviewChoiceChanged(sender,EventArgs.Empty);
                        ReloadProfileNames();
                    }
                    break;
                case "PreviewRemaining":
                    if (previewRun!="") await ShowPlanPreview(previewRun);
                    break;
                case "StartRemaining":
                    await StartReviewed(false);
                    break;
                case "StartProtected":
                    await StartReviewed(true);
                    break;
                case "TimerDetails":
                case "TimerHistory":
                    await ToggleTimerDetails(name=="TimerHistory");
                    break;
                case "Today":
                case "TodayRefresh":
                    ShowToday(name=="TodayRefresh");
                    break;
                case "TodayRange":
                case "TodayGame":
                    ChangeReceiptPeriod(name);
                    break;
                case "DismissPreview":
                    previewGeneration++;
                    ClearPreviewActions();
                    SetVisibility(Element("PreviewBody"),false);
                    SetElement("PreviewResult","Text","");
                    break;
                case "Website":
                    using (Process.Start(new ProcessStartInfo("https://aasharp.io/"){UseShellExecute=true})) { }
                    break;
                case "ShowAnnouncements":
                    await Gui.ShowAnnouncements();
                    break;
                case "RetryResources":
                    WatchResources(retry:true);
                    break;
                case "CheckMcp":
                    await ShowMcpCheck();
                    break;
                case "CopyMcpTest":
                    CopyMcpPrompt();
                    break;
                case "Copy":
                    var config=await Task.Run(McpConfig);
                    CopyText(Json(config));
                    pageMessage="已复制。在本机助手的 MCP 设置中导入即可。";
                    break;
                case "Stop":
                    string target=displayedStopId;
                    if (target=="") break;
                    SetElement("Stop","IsEnabled",false);
                    var stopped=await Task.Run(()=>Invoke("stop",StopRequest(target)));
                    pageMessage=Flag(stopped,"ok")?"已请求停止本轮任务。":
                        Str(stopped,"message","停止请求未确认，请在主页核对。");
                    break;
                case "Verify":
                    inspecting=true;
                    RenderPage(Current());
                    Obj? before;
                    lock(OperationGate) before=SetupStatus;
                    var result=await Task.Run(()=>Provision("verify",new(),connectForCheck:true));
                    RecordVerification(before,result);
                    pageMessage=Flag(result,"ok")?"已确认游戏主界面，截图和连接正常。":Str(result,"message","请检查游戏连接。");
                    break;
                case "Setup":
                    var box=Type.GetType("System.Windows.MessageBox, PresentationFramework",true)!;
                    var buttons=Type.GetType("System.Windows.MessageBoxButton, PresentationFramework",true)!;
                    if (box.GetMethod("Show",[typeof(string),typeof(string),buttons])!.Invoke(null,
                        ["检查并补齐模拟器和游戏，可能需要下载文件。不会执行日常。是否继续？","AA#",Enum.Parse(buttons,"OKCancel")])?.ToString()=="OK")
                        QueueSetup(new(){["resume"]=Str(SetupStatus,"next_action")=="resume"});
                    break;
            }
        }
        catch(Exception ex) { pageMessage="未能完成操作，请稍后再试。"; HostError("page",ex); }
        finally {
            if (ReferenceEquals(sender,Element("Verify"))) inspecting=false;
            try { RenderPage(Current()); } catch(Exception) { }
        }
    }
}
