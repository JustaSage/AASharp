using MaaWpfGui.Configuration.Factory;
using MaaWpfGui.Helper;
using System.Reflection;
using System.Text.Json.Nodes;

namespace MaaWpfGui.Constants {
    public static class MaaUrls {
        public const string UserAgreement="https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/dev-v2/terms-of-service.md";
    }
}

public class TestGuideConfig {
    public int GuideStep {get;set;}
    public const int CurrentGuideTutorialVersion=2;
    public int GuideTutorialVersion {get;set;}=1;
}

public class TestGuideSettings {
    public TestGuideSettings TaskSettingVisibilities=>this;
    public bool Guide {get;set;}=true;
    public static int GuideMaxStep=>7;
    public int GuideStepIndex {get=>ConfigFactory.Root.Gui.GuideStep;set=>ConfigFactory.Root.Gui.GuideStep=value;}
    public bool GuideUserAgreementOpened {get;set;}
    public string GuideNextGateTip=>GuideUserAgreementOpened ? null : "Read first";
    public int LinkClicks;
    public void OnGuideUserAgreementClick() { ++LinkClicks; GuideUserAgreementOpened=true; }
    public int Completions;
    public void DoneGuide() {
        if (GuideStepIndex<2) throw new Exception("Agreement bypassed");
        ++Completions;
        Guide=false;
        GuideStepIndex=GuideMaxStep;
        ConfigFactory.Root.Gui.GuideTutorialVersion=TestGuideConfig.CurrentGuideTutorialVersion;
    }
}

internal static class GuideChecks {
    public static void Run(System.Windows.TitleModel root) {
        var gui=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="MaaGuiBridge").GetType("Gui",true);
        var method=gui.GetMethod("FinishGuide",BindingFlags.Static|BindingFlags.NonPublic);
        var settings=Instances.SettingsViewModel;
        var queue=Instances.TaskQueueViewModel;
        root.Items.Add(queue);
        root.ActiveItem=settings;
        ConfigFactory.CurrentConfig.ConnectSettings.AutoDetect=false;
        string Finish(string profile="test")=>(string)method.Invoke(null,[profile,"Official","127.0.0.1:12345","adb.exe",""]);
        void Check(bool ok) { if(!ok) throw new Exception("Guide transition failed"); }
        Check(Finish("changed")=="changed" && settings.GuideStepIndex==0 && root.ActiveItem==settings);
        Check(Finish()=="agreement" && settings.GuideStepIndex==1 && !settings.GuideUserAgreementOpened);
        settings.GuideUserAgreementOpened=true;
        Check(Finish()=="agreement" && settings.Completions==0 && settings.Guide);
        const BindingFlags flags=BindingFlags.Static|BindingFlags.NonPublic;
        var cli=gui.Assembly.GetType("AASharp.Cli",true);
        void Set(string key,object value)=>cli.GetField(key,flags).SetValue(null,value);
        bool Confirm(JsonObject input)=>((JsonObject)cli.GetMethod("ConfirmAgreement",flags)
            .Invoke(null,[input]))["ok"].GetValue<bool>();
        bool ConfirmViaHost(JsonObject input)=>((JsonObject)cli.GetMethod("ReceiveDesktop",flags)
            .Invoke(null,["confirm_agreement",input]))["ok"].GetValue<bool>();
        void Pending() {
            var target=Activator.CreateInstance(gui.GetNestedType("GuideTarget",BindingFlags.NonPublic),
                ["test","Official","127.0.0.1:12345","adb.exe",""]);
            Set("reviewTarget",target);
            cli.GetProperty("SetupStatus",flags).SetValue(null,new JsonObject {["code"]="MAA_AGREEMENT_REQUIRED"});
            var status=(JsonObject)cli.GetMethod("DesktopStatus",flags).Invoke(null,null);
            Check(status["setup_changed_at"].GetValue<long>()>0 &&
                status["setup"]["code"].GetValue<string>()=="MAA_AGREEMENT_REQUIRED");
            Set("AllowMcp",true);
        }
        settings.GuideUserAgreementOpened=false;
        var yes=new JsonObject {["accept"]=true};
        Check(!Confirm(yes));
        Pending();
        Check(!Confirm(new()) && !Confirm(new() {["accept"]="true"}));
        Check(ConfirmViaHost(new() {["accept"]=false}) && !Confirm(yes));
        Pending(); Set("AllowMcp",false); Check(!Confirm(yes));
        Pending(); ConfigFactory.CurrentConfig.ConnectSettings.AutoDetect=true;
        Check(!Confirm(yes)); ConfigFactory.CurrentConfig.ConnectSettings.AutoDetect=false;
        Check(settings.LinkClicks==0 && settings.GuideStepIndex==1);
        Pending(); Check(ConfirmViaHost(yes) && !ConfirmViaHost(yes));
        Check(settings.LinkClicks==1 && settings.GuideStepIndex==2);
        Console.WriteLine("Agreement missing, malformed, declined, revoked, changed device and single use passed");
        root.ActiveItem=settings;
        Check(Finish()=="completed" && !settings.Guide && root.ActiveItem==queue);
        Check(ConfigFactory.Root.Gui.GuideStep==7 && ConfigFactory.Root.Gui.GuideTutorialVersion==2);
        root.ActiveItem=settings;
        Check(Finish()=="already_complete" && root.ActiveItem==settings && settings.Completions==1);
        Console.WriteLine("Guide agreement, target, completion, persistence and tab checks passed");
    }
}
