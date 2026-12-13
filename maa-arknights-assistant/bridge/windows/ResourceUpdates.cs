// SPDX-License-Identifier: AGPL-3.0-only

internal static partial class Gui
{
    internal static Obj? ProgramUpdate()
    {
        try
        {
            var assembly=System.Reflection.Assembly.GetEntryAssembly()?.GetName();
            if (assembly?.Name!="MAA" || assembly.Version==null) return null;
            var update=Get(Get(Factory,"Root"),"Update");
            return AASharp.Cli.ProgramStatus(assembly.Version,Optional(update,"Name") as string,
                Optional(update,"UpdatePackage") as string,AppContext.BaseDirectory);
        }
        catch (Exception) { return null; } // An optional read cannot stop a queue or a native update.
    }

    static object UpdateSettings => Get(T("ViewModels.UI.SettingsViewModel"),"VersionUpdateSettings");

    // ShowUpdateOrDownload in these releases takes the release-notes path
    // instead of the normal program + resource checks on the first relaunch.
    internal static (bool Enabled,bool AfterUpgrade) ResourceStartup()
    {
        var dialog=Get(T("Helper.Instances"),"VersionUpdateDialogViewModel");
        if (dialog.GetType().Assembly.GetName().Version is not { Major:6,Minor:23,Build:3 or 4,Revision:0 } ||
            Get(UpdateSettings,"StartupUpdateCheck") is not true) return (false,false);
        var bootstrap=T("Main.Bootstrapper");
        if (Get(bootstrap,"IsDemoMode") is true || Get(bootstrap,"IsCoreInitSkipped") is true ||
            Get(bootstrap,"IsResourceBroken") is true || Call(dialog,"IsDebugVersion",(object)null!) is true)
            return (false,false);
        return (true,(bool)Get(dialog,"IsFirstBootAfterUpdate"));
    }

    internal static Task CheckResourcesAfterUpgrade() =>
        (Task)Call(T("Models.ResourceUpdater"),"ResourceUpdateAndReloadAsync")!;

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
