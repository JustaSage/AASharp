// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;

internal static partial class Gui
{
    static object UpdateSettings => Get(T("ViewModels.UI.SettingsViewModel"),"VersionUpdateSettings");

    internal static AASharp.ResourceView ResourceStatus()
    {
        var settings=UpdateSettings;
        var source=Get(Get(Get(Factory,"Root"),"Update"),"UpdateSource").ToString();
        if (source is not ("GitHub" or "MirrorChyan")) throw new NotSupportedException();
        bool pending=!string.IsNullOrWhiteSpace(Optional(settings,"NewResourceFoundInfo") as string);
        return new((DateTimeOffset)Get(settings,"ResourceDateTime"), source,
            (bool)Get(settings,"AutoDownloadUpdatePackage"), (bool)Get(settings,"IsCheckingForUpdates"),
            pending,(pending || source=="MirrorChyan") && Get(Get(settings,"CurrentUpdateCredential"),"Status").ToString()=="Valid");
    }

    // After MAA's free version check, reuse the public download and idle
    // reload from ManualUpdateResource without requesting the version twice.
    // For a verified source let MAA handle its own authenticated retry.
    // Never read a token, switch the source or construct a download URL.
    internal static async Task UpdateNotifiedResources()
    {
        var settings=UpdateSettings;
        var state=ResourceStatus();
        if (!state.Auto || !state.Pending || state.Checking || HasNativeTask) return;
        if (state.VerifiedSource)
        {
            await (Task)Call(settings,"ManualUpdateResource")!;
            return;
        }
        var updater=T("Models.ResourceUpdater");
        var checking=Property(settings,"IsCheckingForUpdates");
        checking.SetValue(settings,true);
        bool downloaded;
        try
        {
            downloaded=await (Task<bool>)Call(updater,"UpdateFromGithubAsync",CancellationToken.None)!;
        }
        finally { checking.SetValue(settings,false); }
        if (downloaded) await (Task)Call(updater,"ResourceReloadWhenIdleAsync")!;
    }
}

namespace AASharp
{
    internal static partial class Cli
    {
        static readonly ResourceWatch ResourceUpdates=new();
        static IDictionary? noticeDictionary;
        static bool resourceReady;
        internal static bool ApplyingResources => ResourceUpdates.Applying;
        static DateTimeOffset retryBinding;

        // Only replace the resource notification. Never rewrite the shared
        // program/credential warning or change the selected update source.
        static void BindResourceNotice(bool enabled)
        {
            const string key="Settings.Update.MirrorChyan.ResourceUpdate.Tip";
            var app=Type.GetType("System.Windows.Application, PresentationFramework")?.GetProperty("Current")?.GetValue(null);
            if (app==null || Property(app,"Resources") is not object resources ||
                Property(resources,"MergedDictionaries") is not IList dictionaries) return;
            if (!enabled)
            {
                if (noticeDictionary!=null) dictionaries.Remove(noticeDictionary);
                noticeDictionary=null;
                return;
            }
            bool chinese=Gui.AnnouncementLanguage.StartsWith("zh",StringComparison.OrdinalIgnoreCase);
            string tip=chinese ? "发现游戏资源更新 {0}。AA# 将在空闲时通过 GitHub 自动更新。" :
                "Game resource update found ({0}). AA# will update from GitHub when idle.";
            noticeDictionary??=(IDictionary)Activator.CreateInstance(
                Type.GetType("System.Windows.ResourceDictionary, PresentationFramework",true)!)!;
            if (noticeDictionary[key] as string!=tip) noticeDictionary[key]=tip;
            if (!dictionaries.Contains(noticeDictionary)) dictionaries.Add(noticeDictionary);
        }

        // Part of the existing WPF heartbeat. Neither MCP nor a second scheduler
        // needs to run for the duration of a game or a long-lived tray session.
        static void WatchResources(bool retry=false)
        {
            if (!StartupHook.Managed || DateTimeOffset.UtcNow<retryBinding) return;
            try
            {
                var view=Gui.ResourceStatus();
                if (mirrorNotice && (view.Source!="MirrorChyan" || view.VerifiedSource || !Gui.MirrorUnconfigured()))
                    mirrorNotice=false;
                BindResourceNotice(view.Auto);
                bool idle=view.Pending && !view.Checking && !ResourceUpdates.Running && view.Auto &&
                    !Gui.HasNativeTask && !SettingUp && !inspecting && !Active();
                if (ResourceUpdates.Observe(view,DateTimeOffset.UtcNow,idle,retry))
                    _=FinishResourceUpdate();
                RenderResources(view);
                resourceReady=true;
            }
            catch (Exception)
            {
                // An upstream GUI without the known binding must keep working.
                resourceReady=false;
                retryBinding=DateTimeOffset.UtcNow.AddSeconds(10);
                try { BindResourceNotice(false); } catch (Exception) { }
            }
        }

        static async Task FinishResourceUpdate()
        {
            try { await Gui.UpdateNotifiedResources(); }
            catch (Exception) { /* Show the verified outcome, never a URL or native exception. */ }
            finally { ResourceUpdates.Finished(DateTimeOffset.UtcNow); }
        }

        internal static Obj? ResourceReport()
        {
            if (!StartupHook.Managed || !resourceReady) return null;
            var result=ResourceUpdates.Report();
            if (mirrorNotice && result!=null) result["program_notice"]="mirror_requires_cdk";
            return result;
        }

        static void RenderResources(ResourceView view)
        {
            var panel=Element("GameResources");
            SetVisibility(panel,true);
            string version=view.Version==DateTimeOffset.MinValue ? "" : view.Version.ToLocalTime().ToString("MM-dd HH:mm")+"  ·  ";
            string message=ResourceUpdates.State switch
            {
                "updating"=>"正在使用 MAA 更新游戏资源",
                "loading"=>"已下载，等待 MAA 空闲后加载",
                "pending"=>"发现新资源，空闲后自动更新",
                "retry"=>$"更新未完成，{ResourceUpdates.RetryAt.ToLocalTime():HH:mm} 自动重试",
                "unverified"=>"未确认资源已加载，请查看 MAA 更新设置",
                "applied"=>"资源已更新并加载",
                "disabled"=>"自动下载已关闭，可在 MAA 更新设置中开启",
                _=>"检测到新资源后自动更新"
            };
            string channel=ResourceUpdates.State is "applied" or "updating" && ResourceUpdates.DownloadSource is { } route
                ? "  ·  "+route : "";
            string text=version+message+channel;
            if (Property(Element("ResourceStatus"),"Text") as string!=text)
                SetElement("ResourceStatus","Text",text);
            var hint=Element("MirrorNotice");
            if (mirrorNotice)
            {
                string detail=Gui.AnnouncementLanguage.StartsWith("zh",StringComparison.OrdinalIgnoreCase) ?
                    "MAA 程序更新使用 Mirror 酱时需要 CDK。也可以在「更新设置」中选择 GitHub。" :
                    "MAA app updates via MirrorChyan require a CDK. You can select GitHub in Update Settings.";
                if (Property(hint,"Text") as string!=detail) SetProperty(hint,"Text",detail);
            }
            SetVisibility(hint,mirrorNotice);
            SetVisibility(Element("RetryResources"),ResourceUpdates.State=="retry");

            static void SetVisibility(object element,bool show)
            {
                var visibility=Property(element,"Visibility")!;
                string desired=show ? "Visible" : "Collapsed";
                if (visibility.ToString()!=desired) SetProperty(element,"Visibility",Enum.Parse(visibility.GetType(),desired));
            }
        }
    }
}
