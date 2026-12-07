// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    // The official GUI changes Profile by restarting itself. Only this precise
    // boundary between complete queues can be continued by a replacement host.
    // No automatic continuation is allowed after an interrupted StartUp/Fight.
    const int ProfileHandoffSeconds = 120;

    static bool PendingHostedHandoff(Obj job) =>
        Str(job, "scope") == "profiles" && Str(job, "state") == "preparing" &&
        job["hosted_handoff"] is Obj transfer && Num(transfer, "expires") > Now();

    sealed class WorkflowReplacedException : Exception;

    // Call only under workflow.lock. The initial queued job has no owner yet.
    static void EnsureHostedOwner(Obj job)
    {
        var current = Current();
        bool unclaimed = Str(current, "state") == "queued" && current["worker_pid"] == null;
        if (Str(current, "id") != Str(job, "id") || !ActiveStates.Contains(Str(current, "state")) ||
            current["hosted_handoff"] != null || (!unclaimed && (Int(current, "worker_pid") != Environment.ProcessId ||
            !JsonNode.DeepEquals(current["worker_birth"], job["worker_birth"]))))
            throw new WorkflowReplacedException();
    }

    static byte[] HandoffMac(Obj job, byte[] key)
    {
        var snapshot = job.DeepClone().AsObject();
        snapshot["hosted_handoff"]!.AsObject().Remove("mac");
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(Json(snapshot)));
    }

    static bool AuthenticHandoff(Obj job, byte[] key)
    {
        if (job["hosted_handoff"] is not Obj transfer) return false;
        string mac = Str(transfer, "mac");
        return mac.Length == 64 && mac.All(char.IsAsciiHexDigit) &&
            CryptographicOperations.FixedTimeEquals(Convert.FromHexString(mac), HandoffMac(job, key));
    }

    // The bridge and workflow share a process. Only the random ticket number
    // goes through the file mailbox; the signing key never goes to disk.
    sealed record RestartTicket(string Id, string From, string Target, string Key);
    static RestartTicket? restartTicket;

    internal static string ConsumeHostedTicket(string? id, string from, string target)
    {
        var ticket = Volatile.Read(ref restartTicket);
        if (!InMaaHost || ticket == null || ticket.Id != id || ticket.From != from || ticket.Target != target ||
            !ReferenceEquals(Interlocked.CompareExchange(ref restartTicket, null, ticket), ticket))
            throw new InvalidOperationException("无效或已使用的配置接续凭据");
        return ticket.Key;
    }

    static void RequestHostedHandoff(Obj job, Obj gui, string name)
    {
        Require(InMaaHost && Int(job, "worker_pid") == Environment.ProcessId && Int(gui, "pid") == Environment.ProcessId &&
                Str(job, "scope") == "profiles" && !Flag(job, "submission_pending") && Flag(gui, "idle"),
                "非空闲宿主或有未决任务，未切换配置");
        var key = RandomNumberGenerator.GetBytes(32);
        var ticket = new RestartTicket(Guid.NewGuid().ToString("N"), Str(gui, "profile"), name,
            Convert.ToHexStringLower(key));
        using (Lock())
        {
            EnsureHostedOwner(job);
            Require(Str(job, "state") == "preparing", "任务尚未进入配置切换阶段");
            job["next_profile"] = name;
            job["updated"] = Now();
            job["hosted_handoff"] = new Obj { ["expires"] = Now() + ProfileHandoffSeconds,
                ["folder"] = Str(gui, "maa_dir"), ["version"] = BuildVersion };
            job["hosted_handoff"]!["mac"] = Convert.ToHexStringLower(HandoffMac(job, key));
            Atomic(Job, job);
        }

        // From here on, never enter the generic worker failure path: it could
        // overwrite a successor's receipt if the old process exits late.
        try
        {
            if (File.Exists(StopPath(job))) throw new OperationCanceledException();
            Require(Interlocked.CompareExchange(ref restartTicket, ticket, null) == null, "已有配置切换请求");
            var reply = Rpc("switch_profile", new Obj { ["pid"] = Environment.ProcessId,
                ["expected_profile"] = ticket.From, ["profile"] = name,
                ["handoff_id"] = ticket.Id });
            Require(Int(reply, "pid") == Environment.ProcessId && Str(reply, "profile") == name &&
                Str(reply, "state") == "restart_requested", "未确认配置切换");
        }
        catch (Exception)
        {
            // A failed request may have reached WPF. Never repeat it. Only
            // close out the exact checkpoint we published, if it still exists.
            try
            {
                using var guard = Lock();
                var current = Current();
                if (AuthenticHandoff(current, key))
                    EndHandoff(current, "未能确认 MAA 接受了配置切换，未继续执行");
            }
            catch (Exception) { /* ReconcileWorker will expire the checkpoint. */ }
        }
        finally
        {
            Interlocked.CompareExchange(ref restartTicket, null, ticket);
            CryptographicOperations.ZeroMemory(key);
        }
    }

    static void EndHandoff(Obj job, string error)
    {
        bool cancelled = File.Exists(StopPath(job));
        job.Remove("hosted_handoff");
        job.Remove("next_profile");
        job["state"] = cancelled ? "stopped" : "needs_attention";
        job["error"] = cancelled ? "已请求停止，未继续下一项" : error;
        job["updated"] = Now();
        Atomic(Job, job);
        try { TerminalEvent(job); } catch (Exception) { }
    }

    static void ValidateHandoff(Obj job, Obj gui)
    {
        var transfer = job["hosted_handoff"]!.AsObject();
        var old = job["target"]!.AsArray();
        var origin = job["hosted_origin"]!.AsArray();
        var names = job["request"]!["profiles"]!.AsArray();
        var done = job["completed"]!.AsArray();
        var receipts = job["receipts"] as Arr ?? new Arr();
        int previousPid = Int(job, "worker_pid");
        string folder = Str(transfer, "folder");
        string currentFolder = Str(gui, "maa_dir");
        Require(PendingHostedHandoff(job) && Str(transfer, "version") == BuildVersion &&
            Int(job, "worker_protocol") == 1 && !Flag(job, "submission_pending") && job["failed_receipt"] == null &&
            Str(job["request"], "scope") == "profiles" && old.Count == 6 && origin.Count == 6 &&
            old[1]!.GetValue<int>() == previousPid && previousPid > 0 && previousPid != Environment.ProcessId &&
            Int(gui, "pid") == Environment.ProcessId && Str(gui, "platform") == "windows" && Flag(gui, "idle") &&
            Path.IsPathFullyQualified(folder) && Path.IsPathFullyQualified(currentFolder) &&
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)).Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentFolder)), StringComparison.OrdinalIgnoreCase),
            "重启后的进程、应用目录或工作流状态不符");

        Require(names.Count > 0 && Int(job, "total") == names.Count && done.Count <= names.Count &&
            done.Select((entry, index) => entry!.GetValue<int>() == index + 1).All(valid => valid),
            "已完成的配置顺序不一致");
        bool restoring = done.Count == names.Count;
        var expected = (restoring ? origin[2] : names[done.Count])!.GetValue<string>();
        Require(Str(job, "next_profile") == expected && Str(gui, "profile") == expected &&
            old[2]!.GetValue<string>() != expected, "未进入指定配置，未执行后续任务");
        if (restoring)
        {
            var restored = Identity(gui);
            restored[1] = origin[1]!.DeepClone();
            Require(JsonNode.DeepEquals(origin, restored), "初始配置的客户端或设备发生变化");
        }

        // The authenticated prefix must contain exactly the finished phases
        // for each previously completed queue. Never infer success from idle.
        var (preview, pins) = ProfilePlan(gui, job["request"]!.AsObject());
        Require(JsonNode.DeepEquals(pins, job["profile_pins"]), "配置或登录名自提交后发生了变化");
        int at = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Consume(int index, string mode)
        {
            var entry = at < receipts.Count ? receipts[at++] : null;
            var id = Str(entry, "id");
            Require(id.Length > 0 && seen.Add(id) && Int(entry, "index") == index && Str(entry, "mode") == mode &&
                (mode != "switch" || Str(entry, "account_verification") is "current_ocr" or "selected_row"),
                "配置接续缺少可核对的任务回执");
        }
        for (int i = 0; i < done.Count; i++)
        {
            Consume(i + 1, "switch");
            if (preview["runs"]![i]!["tasks"]!.AsArray().Count > 1) Consume(i + 1, "remaining");
        }
        Require(at == receipts.Count && (at == 0 ? !job.ContainsKey("receipt") : Str(job, "receipt") == Str(receipts[at - 1], "id")),
            "发现未完成的配置任务，未接续");
    }

    // Application.Current can exist before the GUI models are initialized.
    // Only a read-only status request may be retried, never a switch or start.
    static Obj? AwaitHostedStatus(Obj job)
    {
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed.TotalSeconds < 30 && PendingHostedHandoff(job) && !File.Exists(StopPath(job)))
        {
            try { return Rpc("status", timeout: 2); }
            catch (Exception e) when (e is TimeoutException or InvalidOperationException) { Thread.Sleep(250); }
        }
        return null;
    }

    static void ResumeHostedWorkflow(string? token)
    {
        if (!InMaaHost || token is not { Length: 64 } || !token.All(char.IsAsciiHexDigit)) return;
        var key = Convert.FromHexString(token);
        Obj job;
        try
        {
            var prior = Current();
            if (!AuthenticHandoff(prior, key) || Int(prior, "worker_pid") == Environment.ProcessId) return;
            // WPF starts the next executable in OnExit, just before the old
            // GUI releases its mailbox. Never treat a reused PID as the owner.
            try
            {
                using var previous = Process.GetProcessById(Int(prior, "worker_pid"));
                if (previous.StartTime.ToUniversalTime().Ticks == prior["worker_birth"]?.GetValue<long>() &&
                    !previous.WaitForExit(15000)) return;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
            var snapshot = AwaitHostedStatus(prior);
            using var lease = Lock();
            job = Current();
            if (!AuthenticHandoff(job, key)) return;
            try
            {
                Require(PendingHostedHandoff(job) && !File.Exists(StopPath(job)), "配置接续凭据已过期或取消");
                Require(snapshot != null, "重启后的 MAA 尚未就绪");
                var gui = VerifiedApp(snapshot, AppPath());
                ValidateHandoff(job, gui);
                using var me = Process.GetCurrentProcess();
                job["target"] = Identity(gui);
                job["worker_pid"] = me.Id;
                job["worker_birth"] = me.StartTime.ToUniversalTime().Ticks;
                job.Remove("next_profile");
                job.Remove("hosted_handoff");
                job["updated"] = Now();
                Atomic(Job, job); // Consume before releasing the lease or invoking a task.
            }
            catch (Exception)
            {
                EndHandoff(job, "无法核实重启后的 MAA 配置、任务回执或目标设备，未执行后续任务");
                return;
            }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
        ContinueWorkflow(job);
    }
}
