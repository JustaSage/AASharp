// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp
{
    internal static partial class Cli
    {
        static string GuideMarker => Path.Combine(Dir,"guide-completed-v2.json");
        static Gui.GuideTarget? reviewTarget;
        static Obj? resumeGuideSetup;

        static void ResumeAfterAgreement()
        {
            var resume=resumeGuideSetup;
            resumeGuideSetup=null;
            reviewTarget=null;
            QueueSetup(resume??new(),verifyOnly:resume==null);
        }

        // The chat client asks the player and relays their explicit reply.
        // No saved preference, generic install permission or default decision.
        static Obj ConfirmAgreement(Obj p)
        {
            if (p.Count!=1 || p["accept"] is not JsonValue value || !value.TryGetValue<bool>(out var accept))
                return Problem("AGREEMENT_DECISION_REQUIRED","需要本人明确答复。","guide","review_maa_agreement",true);
            var target=reviewTarget;
            if (!AllowMcp || target==null || Str(SetupStatus,"code")!="MAA_AGREEMENT_REQUIRED" || !Gui.CanReview(target))
                return Problem("AGREEMENT_NOT_PENDING","当前没有等待确认的 MAA 协议，未执行。","guide","check_status");
            reviewTarget=null;
            if (!accept)
            {
                resumeGuideSetup=null;
                lock(OperationGate) SetupStatus=Problem("MAA_AGREEMENT_DECLINED","已停止，未同意 MAA 用户协议。","guide","none");
                return new Obj { ["ok"]=true,["state"]="declined",["next_action"]="none" };
            }
            Gui.AcceptAuthorizedGuide(target);
            if (InMaaHost) ResumeAfterAgreement();
            return new Obj { ["ok"]=true,["state"]="accepted",["next_action"]="check_status" };
        }

        static Obj? FinishFirstRun(Obj gui,Obj report,bool setup,string account)
        {
            if (!InMaaHost) return null;
            // A deliberate replay via Settings belongs to the player.
            if (File.Exists(GuideMarker)) { report["guide"]="already_complete"; return null; }
            string outcome;
            try
            {
                var target=new Gui.GuideTarget(Str(gui,"profile"),Str(gui,"client"),Str(gui,"address"),
                    Str(gui,"configured_adb"),Str(gui["run"],"id"));
                outcome=(string)StartupHook.OnUi(()=>{
                    reviewTarget=null;
                    resumeGuideSetup=null;
                    var state=Gui.FinishGuide(target.Profile,target.ClientName,target.Address,target.Adb,target.Receipt);
                    if (state=="agreement")
                    {
                        reviewTarget=target;
                        if (setup)
                        {
                            resumeGuideSetup=new Obj { ["resume"]=true };
                            if (account!="") resumeGuideSetup["account"]=account;
                        }
                    }
                    return state;
                }).GetAwaiter().GetResult();
            }
            catch (Exception) { outcome="unsupported"; }
            if (outcome=="agreement")
            {
                report["guide"]="agreement";
                var wait=Problem("MAA_AGREEMENT_REQUIRED","你同意 MAA 用户协议，并授权我这次帮你接受吗？协议可在 MAA「使用指引」中查看。",
                    "guide","review_maa_agreement",true);
                lock(OperationGate) if (!SettingUp) SetupStatus=wait.DeepClone().AsObject();
                return wait;
            }
            if (outcome=="changed") return Problem("TARGET_CHANGED","验证后设备、配置或任务已改变，未结束向导。","guide","verify");
            if (outcome=="unsupported") return Problem("GUIDE_UNVERIFIED","未能确认 MAA 向导状态，请检查设置指引。","guide","review_guide",true);
            Atomic(GuideMarker,new Obj { ["completed"]=true });
            report["guide"]=outcome;
            lock(OperationGate)
                if (Str(SetupStatus,"code")=="MAA_AGREEMENT_REQUIRED") SetupStatus=null;
            return null;
        }

        // Resume once, from a fresh verification, without keeping an MCP client alive.
        static async Task CheckGuideProgress()
        {
            Obj? pending;
            lock(OperationGate) pending=SetupStatus;
            if (Str(pending,"code")!="MAA_AGREEMENT_REQUIRED" ||
                !(bool)await StartupHook.OnUi(()=>Gui.PassedAgreement())) return;
            lock(OperationGate)
                if (ReferenceEquals(SetupStatus,pending)) ResumeAfterAgreement();
        }
    }
}
