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
