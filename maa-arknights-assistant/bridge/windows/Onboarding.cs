// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;

internal static partial class Gui
{
    internal sealed record GuideTarget(string Profile,string ClientName,string Address,string Adb,string Receipt);
    internal static bool MatchesGuide(GuideTarget target) =>
        Idle && !busy && !Pc && ActiveProfile==target.Profile && Client==target.ClientName && runId==target.Receipt &&
        (string)Get(Connect,"Address")==target.Address && (string)Get(Connect,"AdbPath")==target.Adb &&
        !(bool)Get(Connect,"AutoDetect") && !(bool)Get(Connect,"AlwaysAutoDetect") &&
        (bool)Get(Get(T("Helper.Instances"),"AsstProxy"),"Connected");

    // WPF dispatcher only. This is not an RPC verb: the host calls it after
    // verifying the bound device and capture/input state, even on a title screen.
    internal static string FinishGuide(string profile,string client,string address,string adb,string receipt)
    {
        if (!MatchesGuide(new(profile,client,address,adb,receipt))) return "changed";
        var settings=Get(T("Helper.Instances"),"SettingsViewModel");
        var visibility=Get(settings,"TaskSettingVisibilities");
        var config=Get(Get(Factory,"Root"),"Gui");
        var root=Get(MainWindow(),"DataContext");
        int step=(int)Get(settings,"GuideStepIndex");
        int end=(int)Get(settings.GetType(),"GuideMaxStep");
        bool visible=(bool)Get(visibility,"Guide");
        if (end!=7 || step<0 || step>end || (int)Get(config,"GuideStep")!=step || visible!=(step<end))
            return "unsupported";
        if (!visible) return "already_complete";
        // TaskQueue is MAA's first tab. Leave all subsequent tab choices alone.
        var home=Queue;
        if (Get(root,"Items") is not IList pages || pages.Count==0 || !ReferenceEquals(pages[0],home))
            return "unsupported";
        Property(root,"ActiveItem").SetValue(root,home);
        if (!ReferenceEquals(Get(root,"ActiveItem"),home)) return "unsupported";
        // Opening the link alone is not a decision to proceed.
        if (step==0) Property(settings,"GuideStepIndex").SetValue(settings,1);
        if (step<2) return (int)Get(settings,"GuideStepIndex")==1 ? "agreement" : "unsupported";
        var version=config.GetType().GetField("CurrentGuideTutorialVersion")?.GetRawConstantValue();
        if (version is not int expected || Get(config,"GuideTutorialVersion") is not int) return "unsupported";
        Call(settings,"DoneGuide");
        return !(bool)Get(visibility,"Guide") && (int)Get(settings,"GuideStepIndex")==end &&
            (int)Get(config,"GuideStep")==end && (int)Get(config,"GuideTutorialVersion")==expected &&
            ReferenceEquals(Get(root,"ActiveItem"),home) ? "completed" : "unsupported";
    }

    internal static bool PassedAgreement() =>
        (int)Get(Get(T("Helper.Instances"),"SettingsViewModel"),"GuideStepIndex")>=2;

    internal const string AgreementUrl="https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/dev-v2/terms-of-service.md";
    internal static bool CanReview(GuideTarget target)
    {
        var settings=Get(T("Helper.Instances"),"SettingsViewModel");
        return MatchesGuide(target) && (int)Get(settings,"GuideStepIndex")==1 &&
            (bool)Get(Get(settings,"TaskSettingVisibilities"),"Guide") &&
            T("Constants.MaaUrls").GetField("UserAgreement")?.GetRawConstantValue() as string==AgreementUrl;
    }

    internal static void AcceptAuthorizedGuide(GuideTarget target)
    {
        if (!CanReview(target)) throw new InvalidOperationException("当前协议或安装状态已改变");
        var settings=Get(T("Helper.Instances"),"SettingsViewModel");
        Call(settings,"OnGuideUserAgreementClick");
        if (!(bool)Get(settings,"GuideUserAgreementOpened") || Optional(settings,"GuideNextGateTip")!=null)
            throw new InvalidOperationException("MAA 未允许继续");
        Property(settings,"GuideStepIndex").SetValue(settings,2);
        if (!PassedAgreement()) throw new InvalidOperationException("MAA 未进入下一步");
    }
}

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
