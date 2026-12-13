// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    private static Obj Shutdown(Obj p)
    {
        int pid = Int(p, "pid");
        Require(p.Count == 1 && pid > 0, "请传入 status 或 doctor 返回的 GUI 进程号 pid");
        using var lease = Lock();
        Require(!Active(), "工作流尚未结束，未退出 MAA");
        var gui = Connected();
        Require(Str(gui, "platform") == "windows" && Int(gui, "pid") == pid, "GUI 实例不匹配，未退出 MAA");
        Require(Flag(gui, "idle"), "GUI 正忙，未退出 MAA");
        using var process = Process.GetProcessById(pid);
        // Pin the original Windows process handle before asking WPF to exit.
        _ = process.SafeHandle;
        Rpc("shutdown", new Obj { ["pid"] = pid });
        if (process.WaitForExit(5000)) return new Obj { ["ok"] = true, ["pid"] = pid, ["state"] = "exited" };
        return new Obj { ["ok"] = false, ["pid"] = pid, ["state"] = "still_running",
            ["error"] = "已请求正常关闭，5 秒后原进程仍在运行。请核对窗口或托盘状态，未强制结束进程" };
    }

    static Obj StopRequest(string id) => new() { ["workflow_id"]=id };

    private static Obj Stop(Obj input)
    {
        bool targeted=input.ContainsKey("workflow_id");
        string selected=Str(input,"workflow_id");
        Require(input.Count==0 || input.Count==1 && RunId(selected),"请使用有效的工作流编号 workflow_id");
        var job = Current();
        bool active = ActiveStates.Contains(Str(job, "state"));
        void Cancel() { using var file = File.Open(StopPath(job), FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite); }
        if (targeted)
        {
            if (!active || Str(job,"id")!=selected)
                return Problem("WORKFLOW_CHANGED","指定任务已结束或已被另一轮接替。未停止其他任务，请查看当前状态。",
                    "stop","check_status");
            // A later queue may already be running when the client arrives.
            // Only this job's worker can turn its cancellation into a GUI
            // stop, using the receipt it verified against the live target.
            Cancel();
            return new Obj { ["ok"]=true, ["state"]="stopping", ["workflow_id"]=selected };
        }
        if (Str(job, "scope") == "profiles" && Str(job, "state") == "preparing" && Str(job, "next_profile").Length > 0)
        {
            // The old process may already have exited. Do not target the next GUI.
            Cancel();
            return new Obj { ["ok"] = true, ["state"] = "stopping" };
        }
        Obj gui;
        try { gui = Connected(); }
        catch (TimeoutException)
        {
            if (active) Cancel();
            throw;
        }
        if (active) Cancel();
        var receipt = Str(job, "receipt");
        bool owned = active && receipt.Length > 0 && Str(gui["run"], "id") == receipt
            && JsonNode.DeepEquals(Identity(gui), job["target"]);
        if (!Flag(gui, "idle") && (!active || owned))
        {
            var args = new Obj { ["pid"] = Int(gui, "pid") };
            if (owned) args["expected_receipt"] = receipt;
            Rpc("stop", args);
        }
        return new Obj { ["ok"] = true, ["state"] = active || !Flag(gui, "idle") ? "stopping" : "idle" };
    }

    private static Obj Submit(Obj p,ReviewWindow<ReviewedPlan>? local=null)
    {
        using var lease = Lock();
        var window=local ?? Reviews;
        if (window==PageReviews && !PageRequest(p)) return ExpiredPlan();
        var last=Current();
        string planId=Str(p,"plan_id");
        ReviewedPlan? stamp=null;
        if (p.ContainsKey("plan_id"))
        {
            if (MatchReview(last,p,planId,window,out stamp) is Obj problem) return problem;
            p=p.DeepClone().AsObject();
            p.Remove("plan_id");
        }
        Require(!ActiveStates.Contains(Str(last,"state")), "已有任务未结束，请检查 status");
        var gui = Connected(launch:stamp==null,skipAutoRun:true);
        if (stamp!=null && p.ContainsKey("expected_accounts") &&
            RosterPin(p["expected_accounts"],Str(gui,"client"))!=stamp.Roster)
            return ChangedPlan(planId,window);
        Dictionary<string,Obj>? inventory=null;
        string? previous=null;
        if (p.ContainsKey("remaining_from"))
        {
            var (selection,error)=RemainingProfiles(gui,p,false,out inventory,out _);
            if (error!=null) return error;
            previous=Str(p,"remaining_from");
            p=selection!;
        }
        Obj? pins = null;
        Obj preview;
        try
        {
            p = ExpandDailyOptions(gui, p);
            if (Str(p, "scope") == "profiles") (preview, pins) = ProfilePlan(gui, p,inventory:inventory);
            else preview = Plan(gui, p);
        }
        catch (InvalidOperationException) when (stamp!=null)
        {
            return ChangedPlan(planId,window);
        }
        if (stamp!=null)
        {
            if (PlanTarget(gui,preview,pins)!=stamp.Target) return ChangedPlan(planId,window);
            if (pins!=null && (RotationUpdate(gui,pins.Select(p=>p.Key))?.ToJsonString() ?? "")!=stamp.PendingUpdate)
                return ChangedUpdate(planId,window);
            if (stamp.Expected>0) preview["expected_count"]=stamp.Expected;
        }
        if (preview["missing_allow"] is Arr {Count:>0} missing)
            return new Obj { ["ok"]=false, ["code"]="RESOURCE_APPROVAL", ["missing_allow"]=missing.DeepClone(),
                ["error"]="请核对资源授权 " + string.Join(", ",missing) };
        CheckPlan(gui, preview);
        var updates = CheckUpdates(gui);
        if (updates.Any(item => item.Value?.ToString() == "in_progress"))
            return new Obj { ["ok"] = false, ["state"] = "update_in_progress", ["updates"] = updates,
                ["error"] = "MAA 本体或资源更新正在进行，任务未提交。请在更新结束后再执行" };

        var cursor = LatestEvent();
        var id = Guid.NewGuid().ToString("N");
        var request = p.DeepClone().AsObject();
        var job = new Obj { ["id"] = id, ["state"] = "queued", ["scope"] = Str(preview, "scope"),
            ["completed"] = new Arr(), ["target"] = Identity(gui), ["request"] = request,
            ["worker_protocol"] = 1, ["updates"] = updates.DeepClone(), ["created"] = Now() };
        var observedAt=DateTimeOffset.UtcNow;
        CarryReceipts(last,job,observedAt);
        if (pins != null)
        {
            job["profile_pins"] = pins;
            job["total"] = pins.Count;
            job["profile_phases"] = ProfilePhases(preview);
            job["profile_host"] = ProfileHost(gui);
            if (previous!=null)
            {
                job["continued_from"]=previous;
                CarryRotation(last,job,observedAt);
            }
        }
        else job["queue_pin"] = Pin(CanonicalPlan(preview["tasks"])!);
        request.Remove("expected_accounts");
        if (stamp!=null)
        {
            if (stamp.Roster!="") job["roster_pin"]=stamp.Roster;
            job["plan_submission"]=SubmissionMark(planId);
            if (ConsumeReview(planId,window,stamp) is Obj change) return change;
        }
        else if (p.ContainsKey("expected_accounts"))
            job["roster_pin"] = RosterPin(p["expected_accounts"], Str(gui, "client"));
        Atomic(Job, job);
        try
        {
            if (DesktopOwner || InMaaHost) RunOwnedJob(id);
            else StartWorker(id);
        }
        catch (Exception error)
        {
            job["state"] = "failed";
            job["error"] = error.Message;
            job["updated"] = Now();
            Atomic(Job, job);
            TerminalEvent(job);
            throw;
        }
        return new Obj { ["ok"] = true, ["id"] = id, ["state"] = "queued", ["plan"] = preview, ["stop_request"]=StopRequest(id),
            ["event_cursor"] = cursor, ["updates"] = updates };
    }

    private static Obj ActivateProfile(Obj old, string name, Action cancel)
    {
        cancel();
        if (Str(old, "profile") == name) return old;
        var reply = Rpc("switch_profile", new Obj { ["pid"] = Int(old, "pid"),
            ["expected_profile"] = Str(old, "profile"), ["profile"] = name });
        Require(Int(reply, "pid") == Int(old, "pid") && Str(reply, "profile") == name &&
            Str(reply, "state") == "restart_requested", "未确认 MAA 接受了本次配置切换");
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromMinutes(1))
        {
            cancel();
            Obj next;
            try { next = Rpc("status", timeout: 2); }
            catch (Exception ex) when (ex is TimeoutException or InvalidOperationException)
            {
                Thread.Sleep(250);
                continue;
            }
            if (Int(next, "pid") != Int(old, "pid"))
            {
                var original = Str(old, "maa_dir");
                var folder = Str(next, "maa_dir");
                Require(Int(next, "pid") > 0 && Str(next, "platform") == "windows" &&
                    Str(next, "profile") == name && Flag(next, "idle") &&
                    Path.IsPathFullyQualified(original) && Path.IsPathFullyQualified(folder) &&
                    string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(original)),
                        Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase),
                    "重启后的 MAA、配置或空闲状态不符，已停止");
                cancel();
                return VerifiedApp(next, AppPath());
            }
            Thread.Sleep(250);
        }
        throw new TimeoutException("等待官方 MAA 重启并加载指定配置超时，未提交任务");
    }

    private static void Workflow(string key)
    {
        var job = Current();
        Require(Regex.IsMatch(key, @"\A[a-f0-9]{32}\z") && Str(job, "id") == key && Str(job, "state") == "queued",
            "此请求已失效");
        // O_EXCL claim: two workers can never submit the same queue.
        using (File.Open(Path.Combine(Dir, "claim-" + key), FileMode.CreateNew, FileAccess.Write)) { }
        ContinueWorkflow(job);
    }

    // A hosted successor enters only after consuming the signed handoff. It
    // never claims a fresh job or starts again at the first account.
    private static void ContinueWorkflow(Obj job)
    {
        using var worker = Process.GetCurrentProcess();
        job["worker_pid"] = worker.Id;
        job["worker_birth"] = worker.StartTime.ToUniversalTime().Ticks;
        var stop = StopPath(job);
        var p = job["request"]!.AsObject();
        var scope = Str(job, "scope");
        using var monitor = new AlertMonitor();

        void Observe(Obj gui)
        {
            try { monitor.Observe(gui, job); }
            catch (Exception) { job["monitor_degraded"] = true; }
        }
        void Update(string state)
        {
            using var lease = InMaaHost ? Lock() : null;
            if (InMaaHost) EnsureHostedOwner(job);
            job["state"] = state;
            job["updated"] = Now();
            Atomic(Job, job);
            if (state is "failed" or "needs_attention")
            {
                // The durable terminal job also lets the next observer reconcile
                // an unavailable event journal without replaying the task.
                try { TerminalEvent(job); }
                catch (Exception) { }
            }
        }
        void Cancel()
        {
            if (File.Exists(stop)) throw new OperationCanceledException("已请求停止，未继续下一项");
        }
        Obj Check(bool applyPlan = true)
        {
            Cancel();
            var gui = VerifiedApp(Rpc("status"), AppPath());
            Require(!InMaaHost || Int(gui, "pid") == Environment.ProcessId, "宿主与当前 GUI 进程不一致");
            Require(JsonNode.DeepEquals(Identity(gui), job["target"]), "GUI 实例、配置或设备发生变化，暂停后续操作");
            if (!applyPlan) Require(Flag(gui, "idle"), "GUI 正忙，未切换配置");
            else if (scope == "profiles")
            {
                var spec = ProfileSpec(gui, p);
                Require(Str(job["profile_pins"], Str(gui, "profile")) == spec.Pin, "配置或登录名自提交后发生了变化");
                CheckPlan(gui, spec.Row);
            }
            else
            {
                var current = Plan(gui, p);
                Require(Str(job,"queue_pin") == Pin(CanonicalPlan(current["tasks"])!),
                    "待执行任务或参数与提交时不一致，已停止后续操作");
                CheckPlan(gui, current);
            }
            return gui;
        }
        void Run(string mode, string? account = null)
        {
            var gui = Check();
            Observe(gui);
            var args = new Obj { ["mode"] = mode, ["pid"] = Int(gui, "pid"),
                ["expected_profile"] = Str(gui, "profile"), ["client"] = Str(gui, "client"),
                ["address"] = Str(gui, "address") };
            if (account != null) args["account"] = account;
            if (mode == "task") args["task"] = Str(p, "task");
            if (mode != "switch")
            {
                var changes = (scope=="profiles" ? ProfileOptions(gui,p) : p)["overrides"] as Obj;
                var edits = changes?.DeepClone().AsObject() ?? new Obj();
                Require(Str(gui,"platform")=="windows","此版本仅支持 Windows MAA");
                // LinkStartWithTasks accepts a subset. Never toggle and save excluded
                // checkboxes, even temporarily, while the asynchronous run is active.
                foreach (var key in edits.Select(e=>e.Key).Where(k=>k.EndsWith(".IsEnable",StringComparison.Ordinal)).ToArray())
                    edits.Remove(key);
                if (Int(gui, "queue_selection") == 1)
                {
                    var queue = new Arr();
                    foreach (var (row, index) in TaskRows(gui).Select((r, i) => (r, i)))
                    {
                        var kind = Str(row, "type");
                        if ((mode == "remaining" && kind == "StartUp") ||
                            !SelectedForRun(row, scope, Str(p, "task"), changes)) continue;
                        queue.Add(new Obj { ["index"] = index, ["type"] = kind,
                            ["settings"] = row["settings"]!.DeepClone() });
                    }
                    args["queue"] = queue;
                }
                if (edits.Count != 0) args["overrides"] = edits;
            }
            Update(mode);
            Cancel();
            var proof = mode == "switch" ? new SwitchProof(gui, account!) : null;
            job["submission_pending"] = true;
            Update(mode);
            var receipt = Str(Rpc("start", args), "id");
            Require(receipt.Length > 0, "MAA 未返回任务回执，未重跑");
            job["receipt"] = receipt;
            job["submission_pending"] = false;
            Update(mode);
            var elapsed = Stopwatch.StartNew();
            while (true)
            {
                var status = Rpc("status");
                var run = status["run"];
                Require(Str(run, "id") == receipt && Same(gui, status), "任务回执或 GUI 目标不一致，停止后续操作");
                Observe(status);
                if (File.Exists(stop))
                {
                    if (!Flag(status, "idle"))
                        Rpc("stop", new Obj { ["pid"] = Int(gui, "pid"), ["expected_receipt"] = receipt });
                    Cancel();
                }
                if (Flag(status, "idle") && Str(run, "state") == "completed")
                {
                    var entry = new Obj { ["id"] = receipt, ["mode"] = mode,
                        ["evidence"] = run?["evidence"]?.DeepClone() ?? new Arr() };
                    if (proof != null)
                    {
                        try { entry["account_verification"] = proof.Verify(Cancel); }
                        catch (InvalidOperationException) { job["failed_receipt"] = receipt; throw; }
                    }
                    if (job.ContainsKey("index")) entry["index"] = Int(job, "index");
                    if (mode == "task") entry["task"] = Str(p, "task");
                    // Keep only the actual submitted order for retrospective checks.
                    // The profile may have been edited or restored by the next poll.
                    if (mode is "daily" or "remaining" && args["queue"] is Arr queue)
                        entry["submitted_tasks"]=new Arr(queue.Select(t=>(JsonNode?)JsonValue.Create(Str(t,"type"))).ToArray());
                    entry["confirmed_time"]=Now();
                    (job["receipts"] ??= new Arr()).AsArray().Add(entry);
                    return;
                }
                var state = Str(run, "state");
                if (state is "failed" or "unverified" or "stopped")
                {
                    if (state != "stopped") job["failed_receipt"] = receipt;
                    var reason = Str(run, "reason");
                    if (reason.Length == 0) reason = Str(run, "error", "MAA 任务未成功");
                    throw new InvalidOperationException(reason);
                }
                Require(elapsed.Elapsed < TimeSpan.FromHours(6), "等待回执超时，请核对 GUI。未重跑");
                Thread.Sleep(1000);
            }
        }
        bool Activate(string name)
        {
            var current = Check(false);
            if (InMaaHost && Str(current, "profile") != name)
            {
                Cancel();
                RequestHostedHandoff(job, current, name);
                return false; // The successor alone may update this workflow now.
            }
            job["next_profile"] = name;
            Update("preparing");
            var selected = ActivateProfile(current, name, Cancel);
            job["target"] = Identity(selected);
            job["next_profile"] = null;
            Update("preparing");
            return true;
        }

        Obj gui = new();
        try
        {
            Update("preparing");
            gui = Check(scope != "profiles");
            if (scope != "profiles") ValidateBoundDevice(gui, Cancel);
            var resolved = scope == "profiles" ? gui : ResolveDevice(gui, Cancel);
            if (!ReferenceEquals(gui, resolved))
            {
                job["target"] = Identity(resolved);
                Update("preparing");
                gui = Check();
            }
            var completed = job["completed"]!.AsArray();
            if (scope == "profiles")
            {
                if (InMaaHost) job["hosted_origin"] ??= Identity(gui);
                var original = InMaaHost ? job["hosted_origin"]![2]!.GetValue<string>() : Str(gui, "profile");
                var (_, pins) = ProfilePlan(gui, p);
                Require(JsonNode.DeepEquals(pins, job["profile_pins"]), "官方配置在排队后已更改，未开始轮换");
                job["total"] = pins.Count;
                Update("preparing");
                foreach (var name in p["profiles"]!.AsArray().Skip(completed.Count))
                {
                    int index = completed.Count + 1;
                    job["index"] = index;
                    if (!Activate(name!.GetValue<string>())) return;
                    var selected = Check();
                    ValidateBoundDevice(selected, Cancel);
                    Run("switch", Wake(selected));
                    var profileEdits=ProfileOptions(selected,p)["overrides"] as Obj;
                    if (TaskRows(selected).Any(t => Str(t, "type") != "StartUp" &&
                        SelectedForRun(t, scope, "", profileEdits)))
                        Run("remaining");
                    completed.Add(index);
                    Update("preparing");
                }
                if (!Activate(original)) return;
            }
            else if (scope == "all")
            {
                Update("scanning");
                var found = Scan(gui, Cancel, true);
                if (!Flag(found, "ok") || !Flag(found, "complete"))
                {
                    job["error"] = Str(found, "reason", "账号列表未完整核对");
                    job["guidance"] = found["guidance"]?.DeepClone();
                    job["screenshot"] = found["screenshot"]?.DeepClone();
                    Update("needs_attention");
                    return;
                }
                var client = Str(gui, "client");
                var accounts = Selectors(found["accounts"], client);
                if (job.ContainsKey("roster_pin") && Str(job, "roster_pin") != RosterPin(found["accounts"], client))
                {
                    job["error"] = "实际登录列表与预期不符，未同步、切号或执行任务";
                    Update("needs_attention");
                    return;
                }
                Check();
                job["total"] = accounts.Length;
                var mode = Str(p, "task").Length > 0 ? "task" : "remaining";
                if (mode == "remaining")
                {
                    Update("syncing");
                    Cancel();
                    var sync = Rpc("sync", new Obj { ["accounts"] = JsonSerializer.SerializeToNode(accounts),
                        ["pid"] = Int(gui, "pid"), ["expected_profile"] = Str(gui, "profile"),
                        ["client"] = client, ["address"] = Str(gui, "address") });
                    Require(Int(sync, "count") == accounts.Length, "GUI 未确认完整账号数量");
                }
                foreach (var account in accounts)
                {
                    int index = completed.Count + 1;
                    job["index"] = index;
                    Run("switch", account);
                    Run(mode);
                    completed.Add(index);
                    Update(mode);
                }
            }
            else
            {
                if (Str(gui, "connection") == "adb" && Str(gui, "address").Length > 0 && Str(gui, "emulator").Length > 0)
                    Emulator(gui, Cancel);
                Run(Str(p, "task").Length > 0 ? "task" : "daily");
                completed.Add(1);
            }
            Update("completed");
        }
        catch (WorkflowReplacedException) { /* The current owner's checkpoint wins. */ }
        catch (OperationCanceledException ex)
        {
            job["error"] = ex.Message;
            Update("stopped");
        }
        catch (Exception ex)
        {
            job["error"] = ex.Message;
            try { gui = VerifiedApp(Rpc("status", timeout: 2), AppPath()); }
            catch (Exception) { }
            try
            {
                (gui["logs"] ??= new Arr()).AsArray().Add(ex.Message);
                var report = Diagnosis(gui, Num(job, "created"));
                if (Str(report, "repair") == "reconnect" && !File.Exists(stop) &&
                    JsonNode.DeepEquals(Identity(gui), job["target"]))
                {
                    try
                    {
                        VerifiedApp(gui, AppPath());
                        Emulator(gui, Cancel);
                        report["recovery"] = "已确认指定模拟器重新在线，未重跑可能已消耗资源的任务";
                    }
                    catch (Exception error) { report["recovery"] = "重连未成功 " + error.Message; }
                }
                job["diagnosis"] = report;
            }
            catch (Exception) { job["diagnosis"] = new Obj(); }
            Update(Flag(job,"submission_pending") ? "needs_attention" : File.Exists(stop) ? "stopped" : "failed");
        }
    }
}
