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
        return 0;
    }
}
