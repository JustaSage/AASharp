// SPDX-License-Identifier: CC0-1.0
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace AASharp;

internal static partial class Cli
{
    static string DesktopId {
        get {
            using var me=WindowsIdentity.GetCurrent();
            using var process=Process.GetCurrentProcess();
            var channel=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(Path.GetFullPath(Dir).ToUpperInvariant())))[..16];
            return $"AASharp.Desktop.v1.{me.User!.Value}.{process.SessionId}.{channel}";
        }
    }
    static string DesktopMutexName => @"Local\"+DesktopId;
    static bool DesktopOwner=false;
    static bool InMaaHost=false;
    static string? HostLauncher=null;
    static volatile bool AllowMcp=false;
    static Action? ShowDesktop=null;
    static readonly object OperationGate=new();
    static long setupChangedAt;
    static Obj? setupStatus;
    // All writers run under OperationGate, including first-run guide events.
    static Obj? SetupStatus
    {
        get => setupStatus;
        set { setupStatus=value; setupChangedAt=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }
    }
    static bool SettingUp => Str(SetupStatus,"state")=="preparing";

    static void RunOwnedJob(string id) => _=Task.Run(() => {
        try { Workflow(id); }
        catch (Exception) {
            // Do not duplicate a claim. A missing worker will be reconciled on observation.
            var job=Current();
            if (Str(job,"id")==id && Int(job,"worker_pid")==Environment.ProcessId && Active() && !PendingHostedHandoff(job))
                MarkInterrupted(job);
        }
    });

    static void MarkInterrupted(Obj job)
    {
        job.Remove("hosted_handoff");
        job.Remove("next_profile");
        job["state"]="needs_attention";
        job["error"]="AA# 的任务进程已经结束。请先核对 MAA 的执行结果，未自动重试。";
        job["updated"]=Now();
        Atomic(Job,job);
        try { TerminalEvent(job); } catch (IOException) { }
    }

    static void ReconcileWorker()
    {
        static bool Lost(Obj j) {
            if (!ActiveStates.Contains(Str(j,"state")) || Int(j,"worker_protocol")!=1) return false;
            if (j["hosted_handoff"] is Obj) return !PendingHostedHandoff(j);
            if (Int(j,"worker_pid")==0) return Now()-Num(j,"created")>30;
            try {
                using var process=Process.GetProcessById(Int(j,"worker_pid"));
                return process.StartTime.ToUniversalTime().Ticks!=j["worker_birth"]?.GetValue<long>();
            } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }
        if (!Lost(Current())) return;
        using var guard=Lock();
        var job=Current();
        if (Lost(job)) MarkInterrupted(job);
    }

    static Obj QueueSetup(Obj input,bool verifyOnly=false)
    {
        lock(OperationGate)
        {
            if (SettingUp) return SetupStatus!.DeepClone().AsObject();
            var id=Guid.NewGuid().ToString("N");
            var pending=new Obj { ["ok"]=true,["state"]="preparing",["id"]=id,["next_action"]="check_status" };
            SetupStatus=pending;
            _=Task.Run(() => {
                var result=Invoke(verifyOnly?"verify":"setup",input);
                result["id"]=id;
                lock(OperationGate) SetupStatus=result;
            });
            return pending.DeepClone().AsObject();
        }
    }

    static Obj DesktopStatus()
    {
        var result=new Obj { ["ok"]=true, ["authorized"]=AllowMcp, ["host"]=InMaaHost?"MAA":"AA#", ["pid"]=Environment.ProcessId, ["version"]=BuildVersion, ["state"]="running" };
#if MAA_HOST
        result["tab_ready"]=hostScreen!=null;
        result["private_maa"]=InMaaHost;
        result["auto_load"]=StartupHook.Managed;
        if (CurrentConnectionLabel() is string label) result["connection_label"]=label;
#endif
        lock(OperationGate)
        {
            if (SetupStatus!=null) {
                var brief=new Obj();
                foreach(var k in new[]{"ok","id","code","state","stage","next_action","requires_user","retryable","message","guide",
                    "screen","capture","account_count","wake","mode","client","provider","index","live_bridge"})
                    if (SetupStatus.ContainsKey(k)) brief[k]=SetupStatus[k]?.DeepClone();
                result["setup"]=brief;
                result["setup_changed_at"]=setupChangedAt;
            }
        }
        return result;
    }

    static Obj ObserveDesktop(Obj args)
    {
        var status=DesktopRequest("desktop-status",args);
#if MAA_HOST
        return status;
#else
        return DesktopReadiness(status);
#endif
    }

    static void RecordVerification(Obj? before,Obj result)
    {
        lock(OperationGate)
        {
            // An explicit check can supersede an older observation, never a
            // newer setup or an agreement waiting for the user's decision.
            if (!ReferenceEquals(before,SetupStatus) || SettingUp ||
                Str(before,"code") is "MAA_AGREEMENT_REQUIRED" or "MAA_AGREEMENT_DECLINED") return;
            var latest=result.DeepClone().AsObject();
            latest["id"]=Guid.NewGuid().ToString("N");
            SetupStatus=latest;
        }
    }

    static Obj InvokeModel(string action,Obj p,CancellationToken cancellation=default,Action<MaaProgress>? report=null)
    {
        // The transport exposes task state, not the native installation or IPC details.
        static void Trim(JsonNode? value)
        {
            if (value is Arr items) { foreach(var item in items) Trim(item); return; }
            if (value is not Obj obj) return;
            foreach(var key in new[]{"worker_pid","worker_birth","worker_protocol","request","profile_pins",
                "hosted_handoff","hosted_origin","roster_pin","plan_submission","manager","managers","adb","configured_adb","maa_dir","cli","path","root","host_link",
                "terminal_path","shortcut_sha256","bundle","target","emulator","help"})
                obj.Remove(key);
            foreach(var pair in obj) Trim(pair.Value);
        }
        var reply=CallModel(action,p,cancellation,report);
        Trim(reply);
        return reply;
    }

    static Obj CallModel(string action,Obj p,CancellationToken cancellation=default,Action<MaaProgress>? report=null)
    {
        // A reviewed submission belongs to the host that produced the preview.
        // Never start a new host to retry a request with an uncertain outcome.
        if (action=="start" && p.ContainsKey("plan_id")) return DesktopRequest(action,p);
        if (action is "setup" or "start" or "connect" or "repair" or "configure" or "accounts" or "plan" or "profiles")
            return CallHost(action,p,true,cancellation,report);
        if (action=="desktop-status") return ObserveDesktop(p);
        if (action is "verify" or "confirm_agreement") return DesktopRequest(action,p);
        // These operations observe the MAA instance that owns the job. The MCP
        // client must not need write access to the host's file mailbox for a read.
        if (action is "settings" or "schedule" or "status" or "doctor" or "diagnose" or "updates" or
            "capture" or "capture_test" or "screenshot" or "wait_event" or "stop")
        {
            var answer=DesktopRequest(action,p);
            if (Str(answer,"code")!="DESKTOP_REQUIRED") return answer;
            // A detached profile transition may temporarily have no live host.
            // Offline diagnostics and cancellation still work for local clients.
            if (!FixtureBuild && action is not ("status" or "doctor" or "stop" or "wait_event"))
                return answer;
        }
        if (action is "shutdown" or "stop")
        {
            var status=DesktopRequest("desktop-status",new());
            if (Flag(status,"ok") && !Flag(status,"authorized"))
                return Problem("MCP_DISABLED","请在 MAA 的 AA# 页允许本机 MCP 控制。","host","enable_mcp",true);
            if (action=="shutdown" && (!Flag(status,"ok") || Int(p,"pid")!=Int(status,"pid")))
                return Problem("TARGET_CHANGED","当前 MAA 宿主与目标不一致。");
        }
        var result=Invoke(action,p);
        if (action=="status" && !p.ContainsKey("view"))
        {
            var desk=DesktopRequest("desktop-status",new());
            if (desk["setup"]!=null) result["setup"]=desk["setup"]!.DeepClone();
        }
        return result;
    }

    static Obj CallHost(string action,Obj p,bool launch,CancellationToken cancellation=default,Action<MaaProgress>? report=null)
    {
        cancellation.ThrowIfCancellationRequested();
        var result=DesktopRequest(action,p);
        if (!launch || Str(result,"code")!="DESKTOP_REQUIRED") return result;
        // The first connection did not reach a server. Never retry an ambiguous receipt.
        if (action=="setup") {
            cancellation.ThrowIfCancellationRequested();
            var ready=ProvisionPrivateMaa(Path.GetDirectoryName(PrivateMaaExe)!,true,
                Str(p,"offline_maa") is {Length:>0} local ? local : null,report:report,pause:cancellation);
            if (!Flag(ready,"ok"))
            {
#if !MAA_HOST
                if (Str(ready,"code")=="MAA_INSTALL_BUSY" &&
                    MaaTransferView.Read(Path.Combine(LocalPrograms,"AASharp")) is {} progress)
                {
                    var wait=Problem("MAA_INSTALL_BUSY",progress.Summary(true)+"。请稍后再查进度。","maa","check_status");
                    wait["transfer"]=progress.Payload();
                    return wait;
                }
                return SavedTransfer(ready);
#else
                return ready;
#endif
            }
        }
        cancellation.ThrowIfCancellationRequested();
        var gui=Connected(launch:true,skipAutoRun:true);
        var status=WaitForDesktop();
        if (!Flag(status,"ok") || Str(status,"host")!="MAA" || Int(status,"pid")!=Int(gui,"pid"))
            return Problem("BRIDGE_UPDATE_REQUIRED","请在空闲时退出旧版 MAA，再打开 AA#。","host","open_desktop",true);
        // A cancellation can stop a future handoff, never rewind an accepted one.
        cancellation.ThrowIfCancellationRequested();
        return DesktopRequest(action,p);
    }

    static Obj WaitForDesktop()
    {
        // The WPF mailbox becomes ready slightly before the named pipe.
        // Retry only the read. A timed-out control action is never replayed.
        for (int attempt=0;;attempt++)
        {
            var status=DesktopRequest("desktop-status",new());
            if (Str(status,"code")!="DESKTOP_REQUIRED" || attempt>=6) return status;
            Thread.Sleep(180);
        }
    }

    static Obj ReceiveDesktop(string action,Obj p)
    {
        switch(action)
        {
            case "desktop-status": Options(p); return DesktopStatus();
            case "show": Options(p); ShowDesktop?.Invoke(); return new() { ["ok"]=true };
        }
        if (!AllowMcp) return Problem("MCP_DISABLED","请在 MAA 的 AA# 页允许本机 MCP 控制。","desktop","enable_mcp",true);
#if MAA_HOST
        if (action=="confirm_agreement") {
            Options(p,"accept");
            return (Obj)StartupHook.OnUi(()=>ConfirmAgreement(p)).GetAwaiter().GetResult();
        }
#endif
        switch(action)
        {
            case "status":
                var status=Invoke(action,p);
                if (p.ContainsKey("view")) return status;
                if (DesktopStatus()["setup"] is Obj setup) status["setup"]=setup.DeepClone();
                return status;
            case "wait_event":
                Require(Int(p,"timeout",20) is >=0 and <=1,"请通过 MCP 客户端分段等待");
                return Invoke(action,p);
            case "settings": case "schedule": case "doctor": case "diagnose": case "updates": return Invoke(action,p);
            case "capture": case "capture_test": case "screenshot": break;
            case "setup": SetupOptions(p); return QueueSetup(p);
            case "verify":
                Options(p,"host");
                Obj? before;
                lock(OperationGate)
                {
                    if (SettingUp) return Problem("BUSY","正在准备环境，请稍后查询状态。");
                    before=SetupStatus;
                }
                var verified=Invoke(action,p);
                RecordVerification(before,verified);
                return verified;
            case "connect": Options(p,"client","index"); break;
            case "start": case "configure": case "accounts": case "repair": case "plan": case "profiles": case "stop": break;
            default: return Problem("UNKNOWN_ACTION","不支持此操作");
        }
        if (SettingUp) return Problem("BUSY","正在准备环境，请稍后查询状态。");
        return action=="plan" ? PreviewOnHost(p) : Invoke(action,p);
    }

    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle,out uint pid);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle,out uint pid);

    static void CheckPeer(PipeStream pipe)
    {
        uint pid;
        bool found=pipe is NamedPipeServerStream ? GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid)
            : GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid);
        if (!found || pid==0) throw new UnauthorizedAccessException();
        using var peer=Process.GetProcessById(checked((int)pid));
        using var local=Process.GetCurrentProcess();
        if (peer.SessionId!=local.SessionId || peer.MainModule?.FileName is not string path)
            throw new UnauthorizedAccessException();
        if (pipe is NamedPipeClientStream && Path.GetFileName(path).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase))
        {
            var target=AppPath();
            if (target!=null && string.Equals(path,Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase)) return;
            throw new UnauthorizedAccessException();
        }
        if (string.Equals(path,Self,StringComparison.OrdinalIgnoreCase)) return;
        var active=InstalledAssistant(new());
        if (!Flag(active,"ok") || !IsRegularLocal(path) || !IsRegularLocal(Self)
            || !Path.GetFileName(path).Equals("aa#.exe",StringComparison.OrdinalIgnoreCase)
            || BinaryHash(path)!=Str(active,"sha256") || BinaryHash(Self)!=Str(active,"sha256"))
            throw new UnauthorizedAccessException();
    }

    static async Task<Obj> ReceivePacket(Stream pipe,int limit,CancellationToken ct)
    {
        var head=new byte[4];
        await pipe.ReadExactlyAsync(head,ct);
        int size=BitConverter.ToInt32(head);
        Require(size>0 && size<=limit,"无效的消息长度");
        var bytes=new byte[size];
        await pipe.ReadExactlyAsync(bytes,ct);
        return JsonNode.Parse(bytes,documentOptions:new(){AllowDuplicateProperties=false})!.AsObject();
    }
    static async Task SendPacket(Stream pipe,Obj packet,CancellationToken ct)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(packet,Format);
        Require(bytes.Length<=4194304,"消息过长");
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length),ct);
        await pipe.WriteAsync(bytes,ct);
    }

    static async Task ServeDesktop(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe=new NamedPipeServerStream(DesktopId,PipeDirection.InOut,4,PipeTransmissionMode.Byte,
                    PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(stop);
                CheckPeer(pipe);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(5000);
                var request=await ReceivePacket(pipe,135168,deadline.Token);
                // The read deadline must not expire during a slow OCR / emulator operation.
                deadline.CancelAfter(Timeout.Infinite);
                string id=Str(request,"id");
                Require(Int(request,"version")==1 && Guid.TryParseExact(id,"N",out _),"无效的请求");
                Obj result;
                try { result=ReceiveDesktop(Str(request,"action"),request["arguments"]!.AsObject()); }
                catch(Exception e) { result=Failure(e); }
                deadline.CancelAfter(5000);
                await SendPacket(pipe,new(){["id"]=id,["result"]=result},deadline.Token);
            }
            catch(Exception) { if(!stop.IsCancellationRequested) await Task.Delay(100); }
        }
    }

    static Obj DesktopRequest(string action,Obj p)
    {
        using var pipe=new NamedPipeClientStream(".",DesktopId,PipeDirection.InOut,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,TokenImpersonationLevel.Identification);
        try { pipe.Connect(700); }
        catch(TimeoutException) { return Problem("DESKTOP_REQUIRED","请从开始菜单打开 AA#。","desktop","open_desktop",true); }
        CheckPeer(pipe);
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(120));
        string id=Guid.NewGuid().ToString("N");
        try
        {
            SendPacket(pipe,new() { ["version"]=1,["id"]=id,["action"]=action,["arguments"]=p.DeepClone() },deadline.Token).GetAwaiter().GetResult();
            var reply=ReceivePacket(pipe,4194304,deadline.Token).GetAwaiter().GetResult();
            Require(Str(reply,"id")==id,"桌面助手回执不匹配");
            return reply["result"]!.DeepClone().AsObject();
        }
        catch(Exception e) when (e is IOException or OperationCanceledException or JsonException) {
            return Problem("RECEIPT_UNKNOWN","未能核对回执，请先查询状态，勿重复提交。","desktop","check_status");
        }
    }
}
