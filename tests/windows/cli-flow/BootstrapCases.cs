// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    internal static int BootstrapCases()
    {
        string a=new('1',32), b=new('2',32);
        Obj Host(Obj? setup,long at=300) => new() {
            ["ok"]=true, ["state"]="running", ["host"]="MAA", ["version"]=BuildVersion,
            ["private_maa"]=true, ["tab_ready"]=true, ["authorized"]=true, ["auto_load"]=true,
            ["setup"]=setup?.DeepClone(), ["setup_changed_at"]=at
        };
        Obj Verified(string id) => new() { ["ok"]=true, ["state"]="verified", ["code"]="VERIFIED", ["id"]=id,
            ["screen"]=new Obj { ["source"]="MaaCore",["page"]="home" } };
        Obj Saved(string code,string id="",long at=200)
        {
            var record=SetupBrief(Problem(code,"test failure","verify","check_status"));
            if (id!="") record["id"]=id;
            record["recorded_at"]=at;
            return record;
        }
        void Expect(Obj? saved,Obj status,string code,bool ready=false)
        {
            string prior=Json(status), before=saved==null ? "" : Json(saved);
            var result=ResolveBootstrap(saved,status);
            Require(Str(result,"code")==code && Flag(result,"ready")==ready && Flag(result,"installed"),
                $"Expected {code} (ready={ready}), got {Str(result,"code")} (ready={Flag(result,"ready")})");
            Require(prior==Json(status) && (saved==null || before==Json(saved)),"mutated status or record");
        }

        // A previous failure without an id must not hide a newer live verification.
        Expect(Saved("MUMU_SETUP_REQUIRED"), Host(Verified(b)), "VERIFIED",true);
        Expect(Saved("RECEIPT_UNKNOWN"),Host(Verified(a),100),"RECEIPT_UNKNOWN");
        Expect(Saved("RECEIPT_UNKNOWN"),Host(Verified(a),200),"RECEIPT_UNKNOWN");
        Expect(Saved("RECEIPT_UNKNOWN"),Host(Verified(b)),"VERIFIED",true);
        Expect(Saved("GAME_LOGIN_REQUIRED",a),Host(Verified(b)),"VERIFIED",true);
        // A separate, failed final verification for this same request is authoritative.
        Expect(Saved("GAME_LOGIN_REQUIRED",a),Host(Verified(a),100),"GAME_LOGIN_REQUIRED");
        Expect(Saved("GAME_LOGIN_REQUIRED",a),Host(Verified(a)),"GAME_LOGIN_REQUIRED");
        Expect(Saved("RECEIPT_UNKNOWN",a),Host(Verified(a)),"VERIFIED",true);
        Expect(Saved("RECEIPT_UNKNOWN",a),Host(Verified(b),100),"RECEIPT_UNKNOWN");
        var queued=Preparing("setup");
        queued["id"]=b;
        Expect(Saved("GAME_LOGIN_REQUIRED",a),Host(queued),"PREPARING");
        var login=Problem("GAME_LOGIN_REQUIRED","login","verify","resume",true);
        login["id"]=b;
        Expect(Saved("RECEIPT_UNKNOWN"),Host(login),"GAME_LOGIN_REQUIRED");
        Expect(null,Host(null),"INSTALLED");
        var closed=Problem("DESKTOP_REQUIRED","closed","desktop","open_desktop",true);
        Expect(null,closed,"DESKTOP_REQUIRED");
        Expect(SetupBrief(Verified(a),Host(Verified(a))),closed,"DESKTOP_REQUIRED");
        Expect(SetupBrief(queued),closed,"RECEIPT_UNKNOWN");
        Expect(SetupBrief(queued),Host(null),"RECEIPT_UNKNOWN");
        Expect(Saved("MUMU_SETUP_REQUIRED"),closed,"MUMU_SETUP_REQUIRED");
        foreach (string failure in new[]{"MAA_DOWNLOAD_TIMEOUT","MAA_DOWNLOAD_FAILED","MAA_INVALID_PACKAGE","MAA_INSTALL_BUSY"})
        {
            Expect(Saved(failure),closed,failure);
            Expect(Saved(failure),Host(null),"INSTALLED");
            Expect(Saved(failure),Host(Verified(a)),"VERIFIED",true);
        }
        Expect(SetupBrief(Preparing("maa")),Host(null),"INSTALLED");
        Expect(Saved("MUMU_SETUP_REQUIRED"),Problem("PERMISSION_DENIED","denied"),"PERMISSION_DENIED");
        var oldDenial=InstallFailure("PERMISSION_DENIED","private path");
        oldDenial["stage"]="maa";
        oldDenial["retryable"]=true;
        oldDenial["state"]="preparing";
        oldDenial["next_action"]="resume";
        oldDenial["id"]=a;
        var blocked=SetupBrief(oldDenial);
        Require(Flag(blocked,"installed") && !Flag(blocked,"ready") && !Flag(blocked,"ok") &&
            Str(blocked,"stage")=="maa" && Str(blocked,"code")=="PERMISSION_DENIED" &&
            Flag(blocked,"requires_user") && !Flag(blocked,"retryable") &&
            Str(blocked,"next_action")=="review_host_policy" && !blocked.ToJsonString().Contains("private path"),
            "lost access denial after installation");
        Expect(blocked,Host(Verified(a)),"PERMISSION_DENIED");
        foreach (int number in new[]{5,740,1260})
        {
            var error=Failure(new System.ComponentModel.Win32Exception(number,"private path"));
            Require(Str(error,"code")=="PERMISSION_DENIED" && Str(error,"next_action")=="review_host_policy" &&
                !error.ToJsonString().Contains("private path"),"unrecognized system denial");
        }
        Require(!AccessDenied(new System.ComponentModel.Win32Exception(2)),"missing file became a denial");
        var stale=Saved("STALE");
        stale["version"]="0.3.0-preview.1";
        Expect(stale,Host(Verified(b)),"VERIFIED",true);
        var host=Host(Verified(a));
        host["version"]="different";
        Expect(null,host,"BRIDGE_UPDATE_REQUIRED");
        foreach (string field in new[]{"auto_load","private_maa","tab_ready","authorized"})
        {
            host=Host(Verified(a));
            host[field]=false;
            Expect(null,host,field switch {
                "tab_ready"=>"BRIDGE_INCOMPLETE", "authorized"=>"MCP_DISABLED",_=>"BRIDGE_UPDATE_REQUIRED" });
        }
        foreach (string field in new[]{"page","source"})
        {
            var fake=Verified(a);
            fake["screen"]![field]="unknown";
            Expect(null,Host(fake),"VERIFICATION_INCOMPLETE");
        }
        SetupStatus=Verified(a);
        var previous=SetupStatus;
        SetupStatus=queued;
        RecordVerification(previous,login);
        Require(ReferenceEquals(queued,SetupStatus),"older verify replaced pending setup");
        SetupStatus=previous;
        RecordVerification(previous,login);
        Require(Str(SetupStatus,"code")=="GAME_LOGIN_REQUIRED" && Str(SetupStatus,"id")!=a,"verification was not refreshed");
        SetupStatus=Problem("MAA_AGREEMENT_REQUIRED","review");
        RecordVerification(SetupStatus,Verified(b));
        Require(Str(SetupStatus,"code")=="MAA_AGREEMENT_REQUIRED","overwrote pending agreement");
        SetupStatus=null;
        var view=DesktopReadiness(Host(Verified(b)));
        Require(Flag(view["readiness"],"ready") && Num(view["readiness"],"verified_at")==300,"missing verification time");
        Require(!Flag(DesktopReadiness(closed)["readiness"],"ready"),"closed became ready");
        using (var claim=new Mutex(false,BootstrapMutex))
        {
            var preparing=DesktopReadiness(closed.DeepClone().AsObject());
            Require(Str(preparing["readiness"],"code")=="PREPARING" && Str(preparing,"next_action")=="check_status" &&
                !Flag(preparing,"requires_user"),"installation before first connection");
            var denied=DesktopReadiness(Problem("PERMISSION_DENIED","denied"));
            Require(Str(denied["readiness"],"code")=="PERMISSION_DENIED" &&
                Str(denied["readiness"],"next_action")=="review_host_policy" &&
                Str(denied,"next_action")=="review_host_policy" && Flag(denied,"requires_user") && !Flag(denied,"retryable"),
                "ignored denial");
        }
        Console.WriteLine("Setup receipts: new live result, lost reply, final verify failure, closed host, version and permissions passed.");
        CheckTransferReaders();
        return 0;
    }

    static void CheckTransferReaders()
    {
        string root=Path.Combine(LocalPrograms,"AASharp");
        Require(!Path.Exists(root) && !Path.Exists(BootstrapRecord) && File.Exists(Path.Combine(Dir,"fixture-only")),
            "fresh temporary installation required");
        Directory.CreateDirectory(root);
        var asset=MaaAsset(WindowsArch);
        Obj Offline()=>Problem("DESKTOP_REQUIRED","open","desktop","open_desktop",true);
        static Process Reader(params string[] args)
        {
            var start=new ProcessStartInfo(Self) { UseShellExecute=false, CreateNoWindow=true,
                RedirectStandardInput=true, RedirectStandardOutput=true, RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8 };
            foreach (var arg in args) start.ArgumentList.Add(arg);
            return Process.Start(start)!;
        }
        static Obj ReadMcp()
        {
            using var child=Reader("mcp");
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(12));
            try
            {
                var rpc=new JsonLineRpc(child.StandardOutput.BaseStream,child.StandardInput.BaseStream,
                    ignoreNotification:"notifications/message");
                var (status,_)=NativeMcp.CheckWire(rpc,_=>{},stop.Token).GetAwaiter().GetResult();
                child.StandardInput.Close();
                Require(child.WaitForExit(3000) && child.ExitCode==0,"transfer MCP shutdown");
                return status;
            }
            finally { if (!child.HasExited) child.Kill(); }
        }
        static void Expect(MaaProgress expected,Obj brief)
        {
            bool live=expected.Step!=MaaStep.Saved;
            string next=live ? "check_status" : "resume";
            string code=live ? "PREPARING" : "MAA_DOWNLOAD_SAVED";
            var wire=ReadMcp();
            var setup=wire["readiness"]!.AsObject();
            Require(!Flag(wire,"ok") && Str(wire,"code")=="DESKTOP_REQUIRED" && Str(wire,"next_action")==next &&
                Flag(wire,"requires_user")!=live && Str(wire,"message")==Str(wire,"error"),"MCP offline guidance");
            foreach (var result in new[]{brief,setup})
                Require(Str(result,"code")==code && !Flag(result,"ready") && Str(result,"stage")=="maa" &&
                    Str(result,"next_action")==next && JsonNode.DeepEquals(result["transfer"],expected.Payload()) &&
                    !Json(result).Contains(Dir,StringComparison.OrdinalIgnoreCase),"MCP and bootstrap transfer");
            using var cli=Reader("desktop-status","--text");
            Require(cli.WaitForExit(7000),"transfer CLI shutdown");
            var text=cli.StandardOutput.ReadToEnd().Trim();
            Require(text==Human("bootstrap",brief) && text.StartsWith(expected.Summary(false)) &&
                text.Contains(live ? "Setup is running." : "Open AA#"),"human transfer guidance");
            Require(!File.Exists(BootstrapRecord) && !Path.Exists(PrivateMaaExe) &&
                !File.Exists(Path.Combine(Dir,"workflow.json")),"status caused a change");
        }
        using (var claim=ClaimPrivateMaa(root))
        using (var progress=new MaaTransferView(root))
        {
            Require(claim!=null && MaaTransferView.Read(root)==null,"empty frame");
            Require(MaaTransferView.Start(root)==null,"duplicate publisher");
            var item=new MaaProgress(MaaStep.Downloading,asset.Size/2,asset.Size,1048576,true);
            foreach (var invalid in new[]{item with {Step=MaaStep.Saved},item with {Total=asset.Size+1},
                item with {Step=MaaStep.Installing},item with {Step=MaaStep.Copying},item with {Reused=-1}})
            {
                progress.Publish(invalid);
                Require(MaaTransferView.Read(root)==null,"invalid frame");
            }
            progress.Publish(item with {Step=MaaStep.Connecting});
            progress.Publish(item);
            Expect(item,BootstrapStatus(Offline()));
            foreach (var (cancel,progressToken) in new (bool,JsonNode?)[]{(false,null),(false,"setup-one"),(true,47)})
            {
                using var child=Reader("mcp");
                try { CheckSetupConnection(child,progress,item,cancel,progressToken); }
                finally { if (!child.HasExited) child.Kill(); }
            }
            var busy=CallHost("setup",new(),true);
            Require(Str(busy,"code")=="MAA_INSTALL_BUSY" && Str(busy,"next_action")=="check_status" &&
                JsonNode.DeepEquals(busy["transfer"],item.Payload()),"setup ignored concurrent download");
            var denied=DesktopReadiness(PermissionDenied("status"));
            Require(Str(denied["readiness"],"code")=="PERMISSION_DENIED" && denied["readiness"]!["transfer"]==null,
                "transfer hid denial");
            var extracting=new MaaProgress(MaaStep.Extracting,asset.Size,asset.Size,0,false,765,1000);
            progress.Publish(extracting);
            Expect(extracting,BootstrapStatus(Offline()));
            Require(Str(BootstrapStatus(Offline())["transfer"],"phase")=="extracting","local archive state");
            Require(Int(extracting.Payload(),"file_percent")==76 && extracting.Percent==100,"file and package progress");
            using var copy=MaaCache.Acquire(root,asset);
            Require(copy!=null,"temporary cache");
            copy.Write(new byte[65536]);
        }
        var saved=new MaaProgress(MaaStep.Saved,65536,asset.Size,0,true);
        Expect(saved,BootstrapStatus(Offline()));
        foreach (var blocked in new[]{PermissionDenied("maa"),Problem("RECEIPT_UNKNOWN","pending","setup"),
            Problem("MAA_INVALID_PACKAGE","invalid","maa"),Problem("MAA_AGREEMENT_REQUIRED","review")})
            Require(SavedTransfer(SetupBrief(blocked))["transfer"]==null,"cache hid a blocker");
        var network=SavedTransfer(InstallFailure("MAA_DOWNLOAD_TIMEOUT","network"));
        Require(Str(network,"code")=="MAA_DOWNLOAD_TIMEOUT" && Flag(network["transfer"],"can_resume"),"timeout");
        var pending=SetupBrief(Preparing("maa"));
        var lost=SavedTransfer(ResolveBootstrap(pending,Offline()),pending);
        Require(Str(lost,"code")=="MAA_DOWNLOAD_SAVED","missing pre-dispatch progress");
        pending["stage"]="setup";
        var unknown=SavedTransfer(ResolveBootstrap(pending,Offline()),pending);
        Require(Str(unknown,"code")=="RECEIPT_UNKNOWN" && unknown["transfer"]==null,"ambiguous dispatch was replayable");
        Require(MaaCache.Remove(root) && BootstrapStatus(Offline())["transfer"]==null,"stale saved progress");
        Console.WriteLine("Transfer status: independent CLI and MCP processes agree on live and saved state, without launching MAA.");
    }
}
