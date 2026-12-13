// SPDX-License-Identifier: CC0-1.0
// dotnet run --project tests/native-diagnostics
// All GUI callbacks, application files and process identifiers are synthetic.
namespace AASharp;

internal static class NativeDiagnostics
{
    [STAThread]
    public static void Main()
    {
        var test = Directory.CreateTempSubdirectory("aatest-").FullName;
        Environment.SetEnvironmentVariable("MAA_BRIDGE_DIR", test);
        try { Cli.Smoke(test); }
        finally { Directory.Delete(test, true); }
    }
}

internal static partial class Cli
{
    static void CheckDependencyWindow()
    {
        bool previous=setupChinese;
        try
        {
            foreach (bool chinese in new[]{true,false})
            {
                setupChinese=chinese;
                var asset=MaaAsset(WindowsArch);
                foreach (long size in new[]{0L,asset.Size/2,asset.Size})
                {
                    using var prompt=DependencyPrompt(size==0 ? null : new(MaaStep.Saved,size,asset.Size,0,true),null);
                    var controls=(System.Windows.Forms.TableLayoutPanel)prompt.Controls[0];
                    var languages=(System.Windows.Forms.ComboBox)controls.GetControlFromPosition(1,0)!;
                    var message=controls.GetControlFromPosition(0,1)!;
                    var actions=controls.GetControlFromPosition(0,2)!;
                    var pick=actions.Controls.OfType<System.Windows.Forms.Button>()
                        .Single(x=>x.DialogResult==System.Windows.Forms.DialogResult.Yes);
                    var online=(System.Windows.Forms.Button)prompt.AcceptButton!;
                    foreach (bool zh in new[]{chinese,!chinese,chinese})
                    {
                        languages.SelectedIndex=zh ? 0 : 1;
                        string caption=size==0 ? zh ? "下载并安装" : "Download and install" : size==asset.Size
                            ? zh ? "校验并安装" : "Verify and install" : zh ? "继续下载" : "Resume download";
                        Require(online.Text==caption && pick.Text==(zh ? "选择本地 ZIP…" : "Use local ZIP…") &&
                            message.Text.Contains(MaaZipName(WindowsArch)) && message.Text.Contains(MaaProgress.Size(asset.Size)) &&
                            prompt.CancelButton!=pick && prompt.AcceptButton!=pick,"offline choice");
                    }
                }
                using var cancellation=new CancellationTokenSource();
                using var form=new DependencyWindow(cancellation);
                var grid=(System.Windows.Forms.TableLayoutPanel)form.Controls[0];
                var button=(System.Windows.Forms.Button)grid.GetControlFromPosition(1,3)!;
                var bar=(System.Windows.Forms.ProgressBar)grid.GetControlFromPosition(0,1)!;
                var title=grid.GetControlFromPosition(0,0)!;
                var detail=grid.GetControlFromPosition(0,2)!;
                var percent=grid.GetControlFromPosition(1,0)!;
                var state=new MaaProgress(MaaStep.Downloading,78643200,104857600,52428800,true);
                form.Display(state);
                Require(bar.Value==75 && percent.Text=="75%" && button.Enabled && detail.Text.Contains("75 MiB / 100 MiB")
                    && detail.Text.Contains("50 MiB") && title.Text==(chinese ? "正在下载 MAA" : "Downloading MAA"),"progress");
                foreach (var step in new[]{MaaStep.Verifying,MaaStep.Extracting,MaaStep.Installing})
                {
                    form.Display(state with {Step=step,Bytes=state.Total});
                    form.RequestPause();
                    Require(!button.Enabled && !cancellation.IsCancellationRequested && percent.Text=="" &&
                        bar.Style==System.Windows.Forms.ProgressBarStyle.Marquee,"no pause during extraction");
                }
                foreach (var step in new[]{MaaStep.Extracting,MaaStep.Installing})
                {
                    form.Display(state with {Step=step,Bytes=state.Total,Files=250,FileCount=1000});
                    Require(!button.Enabled && bar.Value==25 && percent.Text=="25%" && detail.Text.Contains("250 / 1000")
                        && !detail.Text.Contains("MiB"),"stage progress");
                }
                form.Display(state with {Cached=false,Reused=0});
                form.RequestPause();
                Require(!button.Enabled && !cancellation.IsCancellationRequested && !detail.Text.Contains("50 MiB"),"no saved copy");
                form.Display(state with {Step=MaaStep.Copying,Cached=false,Reused=0});
                Require(!button.Enabled && bar.Value==75 && title.Text==(chinese ? "正在读取并核对本地 MAA 安装包"
                    : "Checking the local MAA package"),"local ZIP progress");
                form.Display(state);
                form.RequestPause();
                form.Display(state);
                Require(!button.Enabled && cancellation.IsCancellationRequested &&
                    title.Text==(chinese ? "正在保存下载进度" : "Saving progress"),"pause request");
            }
        }
        finally { setupChinese=previous; }
        Console.WriteLine("Bilingual dependency progress, reused bytes, cancellation and installation boundary passed.");
    }

    public static void Smoke(string root)
    {
        static void Assert(bool ok, string msg)
        {
            if (!ok) throw new InvalidOperationException(msg);
        }
        Assert(Dir == root, "isolation");
        CheckDependencyWindow();
        var readyHost=new Obj { ["ok"]=true, ["host"]="MAA", ["tab_ready"]=true, ["authorized"]=true,
            ["auto_load"]=true, ["private_maa"]=true, ["version"]=BuildVersion, ["pid"]=87965,
            ["readiness"]=new Obj { ["code"]="VERIFIED", ["ready"]=true },
            ["setup"]=new Obj { ["message"]="personal text", ["profile"]="private profile" } };
        static Obj Report(Obj status) => McpReport("desktop","",status,new Obj { ["tool_count"]=28 });
        var good=Report(readyHost);
        Assert(Flag(good,"ok") && Flag(good,"transport_verified") && Flag(good,"last_game_check_verified") &&
            !Flag(good,"external_client_checked") && !Json(good).Contains("87965") &&
            !Json(good).Contains("personal text") && !Json(good).Contains("private profile"),"local control only");
        foreach (var (property,value,expected) in new (string,JsonNode?,string)[] {
            ("tab_ready",false,"BRIDGE_INCOMPLETE"),("authorized",false,"MCP_DISABLED"),
            ("authorized",null,"DESKTOP_UNCONFIRMED"),("private_maa",false,"BRIDGE_UPDATE_REQUIRED"),
            ("version","old version","BRIDGE_UPDATE_REQUIRED"),("auto_load",false,"BRIDGE_UPDATE_REQUIRED") })
        {
            var changed=readyHost.DeepClone().AsObject();
            changed[property]=value;
            var check=Report(changed);
            Assert(Str(check,"code")==expected && !Flag(check,"ok") && Flag(check,"transport_verified") &&
                !Flag(check,"last_game_check_verified"),"invalid desktop "+property);
        }
        var unavailable=new Obj { ["code"]="DESKTOP_REQUIRED",["ok"]=false };
        foreach (bool online in new[] { false,true })
        {
            var check=(online ? readyHost : unavailable).DeepClone().AsObject();
            foreach (string code in new[] { "PREPARING","RECEIPT_UNKNOWN","PERMISSION_DENIED" })
            {
                check["readiness"]=new Obj { ["code"]=code };
                var pending=Report(check);
                Assert(Str(pending,"next_action")==(code=="PERMISSION_DENIED" ? "review_host_policy" : "check_status") &&
                    Flag(pending,"ok")== (online && code!="PERMISSION_DENIED") && !Flag(pending,"last_game_check_verified"),
                    "MCP must not offer setup or retry "+code);
            }
        }
        var unknown=Report(new Obj { ["ok"]=false, ["code"]="not a public code" });
        Assert(unknown["desktop_online"]==null && !Json(unknown).Contains("not a public code"),"opaque status");
        foreach (string code in new[]{"PERMISSION_DENIED","MCP_ENTRY_INVALID","MCP_CHECK_TIMEOUT","MCP_CHECK_FAILED"})
        {
            var failed=McpReport("launch",code);
            Assert(!Flag(failed,"ok") && !Flag(failed,"transport_verified") && failed["desktop_online"]==null &&
                failed["protocols"]==null && Str(failed,"message")!="","unverified MCP "+code);
        }
        Console.WriteLine("MCP local connection, privacy, pending receipts, disabled permissions and failure states OK");
        foreach (var (incoming,zh,en) in new[] {
            ("0.3.0-preview.10+other","版本号相同","Same AA# version"),
            ("0.3.0-preview.9","比这个安装包新","newer AA#"),
            ("invalid","无法比较","Could not compare") })
        {
            var refusal=NativeInstall.UpgradeConflict("0.3.0-preview.10+one",incoming,true)!;
            var words=SetupError(refusal,InstallFailureText);
            Assert(words.Chinese.Contains(zh) && words.English.Contains(en) &&
                words.English==Human("install",refusal) && !words.English.Contains("AppData"),"localized version feedback");
        }
        Console.WriteLine("Installer and terminal agree on same, older and unknown builds");
        Assert(Str(Current(),"state")=="idle", "no workflow yet");
        Atomic(Job,new Obj { ["state"]="queued" });
        var waits = new List<int>();
        FileStream Hold() => File.Open(Job,FileMode.Open,FileAccess.Read,FileShare.None);
        using (var held=Hold())
        {
            var snapshot=ReadWorkflow(delay => { waits.Add(delay); held.Dispose(); });
            Assert(Str(snapshot,"state")=="queued" && waits.SequenceEqual([10]),"read once unlocked");
        }
        waits.Clear();
        using (Hold())
        {
            try { ReadWorkflow(waits.Add); throw new InvalidOperationException("busy workflow looked idle"); }
            catch (IOException e) when ((e.HResult & 0xffff)==32) { }
            Assert(waits.SequenceEqual([10,20,40,80]),"bounded read attempts");
        }
        using (var held=Hold())
        {
            try
            {
                ReadWorkflow(_ => { held.Dispose(); File.Delete(Job); });
                throw new InvalidOperationException("lost workflow looked idle");
            }
            catch (IOException e) when (e.InnerException is IOException) { }
        }
        File.WriteAllText(Job,"{");
        try
        {
            ReadWorkflow(_ => throw new InvalidOperationException("retry on malformed receipt"));
            throw new InvalidOperationException("corrupt workflow looked idle");
        }
        catch (System.Text.Json.JsonException) { }
        foreach (var invalid in new[] { "{}", """{"state":"future"}""" })
        {
            File.WriteAllText(Job,invalid);
            waits.Clear();
            bool rejected=false;
            try { ReadWorkflow(waits.Add); }
            catch (InvalidOperationException) { rejected=true; }
            Assert(rejected && waits.Count==0,"unknown state without retries");
        }
        File.Delete(Job);
        Console.WriteLine("Workflow read after release, persistent lock, deletion and corrupt record OK");
        TestReceiptHistory();
        TestRotationHistory();
        var now = DateTime.Now;
        string stamp = now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        var debug = Directory.CreateDirectory(Path.Combine(root, "debug")).FullName;
        var gui = new Obj { ["platform"] = "windows", ["pid"] = 42, ["maa_dir"] = root, ["idle"] = true, ["tasks"] = new Arr() };
        var core = Path.Combine(debug, "asst.log");
        var log = Path.Combine(debug, "gui.log");
        // Local log evidence proves at most a timer attempt or an explicit skip.
        // Never infer execution from a nearby queue or from a notification.
        var testNow=new DateTimeOffset(2027,1,2,0,5,0,TimeSpan.Zero);
        var backup=Path.Combine(debug,"gui.bak.log");
        static string TimerLine(string time,string message,string level="INF") =>
            $"[{time}.000][{level}][TaskQueueViewModel]     <18> {message}\r\n";
        File.WriteAllText(backup,TimerLine("2027-01-01 00:04:59","Scheduled start: Timer Index: 7")+
            TimerLine("2027-01-01 23:59:00","Scheduled start: Timer Index: 0"));
        File.WriteAllText(log,
            TimerLine("2027-01-02 00:00:00","Scheduled start notification: Timer Index: 5, Start Time: PRIVATE")+
            TimerLine("2027-01-02 00:02:00","Scheduled start: Timer Index: 2")+
            TimerLine("2027-01-02 00:02:00","Scheduled start skipped: Custom configuration is enabled, but the current configuration does not match the scheduled timer configuration (Timer Index: 2). Current Configuration: PRIVATE, Scheduled Configuration: SECRET","WRN")+
            TimerLine("2027-01-02 00:02:00","Scheduled start: Timer Index: 8")+
            TimerLine("2027-01-02 00:03:00","Scheduled start: Timer Index: 1").Replace("TaskQueueViewModel","Other")+
            TimerLine("2027-01-02 00:06:00","Scheduled start: Timer Index: 4")+
            TimerLine("2027-01-02 00:04:00","Scheduled start: Timer Index: 6").TrimEnd());
        var timerLog=TimerAttempts(gui,testNow,TimeZoneInfo.Utc);
        var attempts=timerLog["triggers"]!.AsArray();
        Assert(attempts.Count==2 && Int(attempts[0],"slot")==3 && Str(attempts[0],"state")=="skipped" &&
            Str(attempts[1],"state")=="triggered" && Int(attempts[1],"slot")==1 && Int(attempts[1],"triggered_day_offset")==-1,
            "cross-midnight, log rotation, rejected timer, no inferred completion");
        Assert(!Json(timerLog).Contains("SECRET") && !Json(timerLog).Contains("PRIVATE"),"no raw profile or login fields");
        var noTimers=new Obj { ["ok"]=true, ["view"]="recent", ["recent"]=timerLog };
        Assert(ScheduleText(noTimers,false).Contains("trigger") && ScheduleText(noTimers,true).Contains("跳过"),"show previous timers when disabled");
        File.WriteAllText(log,string.Concat(Enumerable.Repeat(TimerLine("2027-01-02 00:03:00","Scheduled start: Timer Index: 0"),40)));
        var limited=TimerAttempts(gui,testNow,TimeZoneInfo.Utc);
        Assert(limited["triggers"]!.AsArray().Count==16 && Flag(limited,"truncated"),"bounded history");
        File.Delete(log);
        File.Delete(backup);
        Assert(Str(TimerAttempts(gui,testNow,TimeZoneInfo.Utc),"log_state")=="unavailable","absent logs do not prove no run");
        Console.WriteLine("Native timer log projection, local day, explicit skip, redaction and retention bounds OK");
        var version = @"[INF][VersionUpdateDialogViewModel] <2> New version found: ""v6.24.0""";
        void GuiLine(string v) => File.AppendAllText(log, $"[{stamp}]{v}\r\n");
        void CoreLine(string v) => File.AppendAllText(core, $"[{stamp}][INF][Px42][Tx123] {v}\r\n");
        void EmitCallback(string kind, int id, string task = "Fight") =>
            CoreLine($"Assistant::append_callback | {kind} {{\"taskchain\":\"{task}\",\"taskid\":{id}}}");
        Assert(LatestEvent() == 0 && !Flag(WaitEvent(new Obj { ["timeout"] = 0 }), "cursor_lost") && !File.Exists(AlertPath), "empty alert");
        foreach (var text in new[] { """{ "after":true,"timeout":0 }""", """{"timeout":-1}""", """{"timeout":26}""", """{"timeout":0,"workflow_id":"secret"}""" })
        {
            bool rejected = false;
            try { WaitEvent(JsonNode.Parse(text)!.AsObject()); }
            catch (InvalidOperationException) { rejected = true; }
            Assert(rejected, "reject unsafe args");
        }
        var id = new string('a', 32);
        var rid = new string('b', 32);
        var job = new Obj
        {
            ["state"] = "failed",
            ["id"] = id,
            ["receipt"] = rid,
            ["failed_receipt"] = rid,
            ["target"] = new Arr("windows", 42),
            ["request"] = new Obj { ["task"] = "Fight" },
            ["error"] = "PRIVATE"
        };
        TerminalEvent(job);
        TerminalEvent(job);
        var first = WaitEvent(new Obj { ["timeout"] = 0, ["workflow_id"] = id });
        Assert(LatestEvent() == 1 && Str(first["events"]![0], "kind") == "task_failed" && !Json(first).Contains("PRIVATE"), "sqlite dedup");
        for (int i = 0; i < 65; i++) PublishAlert(new Alert("stalled", "Fight", i.ToString(), rid, id, 30));
        var page = WaitEvent(new Obj { ["timeout"] = 0, ["workflow_id"] = id });
        Assert(page["events"]!.AsArray().Count == 64 && page["next_cursor"]!.GetValue<long>() == 64, "first page");
        Assert(WaitEvent(new Obj { ["timeout"] = 0, ["after"] = 64 })["events"]!.AsArray().Count == 2, "second page");
        Assert(Flag(WaitEvent(new Obj { ["timeout"] = 0, ["after"] = 1000 }), "cursor_lost"), "reset");
        Console.WriteLine("SQLite event storage, input checks, paging and dedup OK");

        GuiLine(version);
        GuiLine("[INF][ResourceUpdater] <2> New version found: 2026-01-02+03:04:05.006, PRIVATE");
        VerifyResources(gui);
        var result = CheckUpdates(gui);
        Assert(Str(result, "program") == "available" && Str(result, "resources") == "available", "update states " + result);
        GuiLine("[INF][PendingUpdateApplier] <2> Delegating pending update apply to external updater: PRIVATE");
        Assert(Str(CheckUpdates(gui), "program") == "in_progress", "in-progress");
        var idle = (Obj)gui.DeepClone();
        idle.Remove("pid");
        Assert(Str(CheckUpdates(idle), "program") == "unknown", "no live pid");
        string cache = Directory.GetFiles(root, "updates-*.json").Single();
        Assert(!File.ReadAllText(cache).Contains("PRIVATE"), "private cache");
        File.WriteAllText(log, "[");
        Assert(Str(CheckUpdates(gui), "program") == "unknown", "truncated");
        File.AppendAllText(log, stamp + "]" + version);
        Assert(Str(CheckUpdates(gui), "program") == "unknown", "partial update line");
        File.AppendAllText(log, "\n");
        Assert(Str(CheckUpdates(gui), "program") == "available", "completed update");
        Console.WriteLine("update decisions, redaction, truncated and partial lines OK");

        var mumu = Directory.CreateDirectory(Path.Combine(root, "MuMu")).FullName;
        string dir = Directory.CreateDirectory(Path.Combine(mumu, "vms", "MuMuPlayer-12.0-0", "configs")).FullName;
        File.WriteAllText(Path.Combine(dir, "customer_config.json"), """{"customer":{"app_keptlive":true}}""");
        string config = Directory.CreateDirectory(Path.Combine(root, "config")).FullName;
        var setting = new Obj
        {
            ["Current"] = "PRIVATE",
            ["Configurations"] = new Obj
            {
                ["PRIVATE"] = new Obj
                {
                    ["Gui"] = new Obj
                    {
                        ["ConnectSettings"] = new Obj
                        {
                            ["Config"] = "MuMuEmulator12",
                            ["TouchMode"] = "MumuExtras",
                            ["Extras"] = new Obj { ["MuMuEmulator12"] = new Obj { ["IsEnabled"] = true, ["EmulatorPath"] = mumu } }
                        }
                    }
                }
            }
        };
        File.WriteAllText(Path.Combine(config, "gui.new.json"), Json(setting));
        CoreLine("asst::Assistant::connect | enter");
        CoreLine("""Assistant::append_callback | ConnectionInfo {"what":"Connected","details":{"config":"MuMuEmulator12"}}""");
        CoreLine("[port_str=18001] [port=18001] [mumu_index=0]");
        CoreLine("[mumu_path_=" + mumu + "] [mumu_inst_index_=0]");
        CoreLine("The fastest way is MumuExtras , cost: 12 ms");
        CoreLine("MuMu display id[id=2] [package_name_=com.hypergryph.arknights]");
        CoreLine("MuMu extras input is ready");
        var cap = CaptureDiagnostic(gui);
        Assert(Flag(cap, "app_keep_alive") && Str(cap, "state") == "enhanced_selected" && Str(cap, "display_client") == "Official" &&
            Str(cap, "input_status") == "ready" && !Json(cap).Contains("PRIVATE"), "keepalive " + cap);
        CoreLine("asst::Controller::get_image screencap failed!");
        Assert(Str(CaptureDiagnostic(gui), "state") == "capture_failed" && CaptureDiagnostic(gui)["selected_method"] == null, "failed selection");
        CoreLine("TaskChainError 连接失败 PRIVATE");
        var diag = Diagnosis(gui);
        Assert(!Json(diag).Contains("PRIVATE") && diag["diagnoses"]!.AsArray().Count > 0, "diagnosis " + diag);
        var past = now.AddDays(-2).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
        File.WriteAllText(core, $"[{past}][INF][Px42][Tx123] The fastest way is MumuExtras , cost: 12 ms\r\n");
        var stale = CaptureDiagnostic(gui);
        Assert(Str(stale, "freshness") == "historical" && stale["selected_method"] == null, "old capture evidence");
        Console.WriteLine("Sanitized diagnostics, capture evidence and stale selections OK");

        Environment.SetEnvironmentVariable("MAA_STALL_SECONDS", "30");
        var tracker = new ProgressTracker();
        EmitCallback("TaskChainError", 1);
        Assert(tracker.Observe(gui, 0).Count == 0, "no historical events");
        EmitCallback("TaskChainError", 2);
        File.Move(core, Path.Combine(debug, "asst.bak.log"));
        EmitCallback("TaskChainError", 3, "Recruit");
        var errors = tracker.Observe(gui, 1);
        Assert(errors.Count == 2 && errors[0].Task == "Fight" && errors[1].Task == "Recruit", "rotate old backup");
        gui["idle"] = false;
        gui["tasks"] = new Arr(new Obj { ["type"] = "Fight", ["status"] = "InProgress" });
        tracker.Observe(gui, 2);
        EmitCallback("TaskChainStart", 4);
        tracker.Observe(gui, 3);
        Assert(tracker.Observe(gui, 34).Single().Kind == "stalled", "stall detect");
        EmitCallback("TaskChainCompleted", 4);
        Assert(tracker.Observe(gui, 36).Single().Kind == "progress_resumed", "resume detect");
        var tail = new ProgressTail();
        var path = Path.Combine(debug, "new.log");
        Assert(!tail.Read(path).Any(), "initial absence");
        File.WriteAllText(path, "partial");
        Assert(!tail.Read(path).Any(), "unclosed line");
        File.AppendAllText(path, " line\n");
        Assert(tail.Read(path).Single().Line == "partial line", "partial line joined");
        File.WriteAllText(path, "new data replacing previous contents\n");
        Assert(tail.Read(path).Single().Line == "new data replacing previous contents", "truncation and regrowth");
        var before = LatestEvent();
        using var observer = new AlertMonitor();
        gui["run"] = new Obj { ["id"] = rid, ["state"] = "running" };
        observer.Observe(gui, job);
        EmitCallback("TaskChainError", 5, "Recruit");
        observer.Observe(gui, job);
        var item = WaitEvent(new Obj { ["after"] = before, ["timeout"] = 0 })["events"]!.AsArray().Single();
        Assert(Str(item, "task") == "Recruit" && Str(item, "workflow_id") == id, "observer receipt");
        Console.WriteLine("tail baselines, rotation, sparse callbacks, monitor, stall and resume OK");
    }
}
