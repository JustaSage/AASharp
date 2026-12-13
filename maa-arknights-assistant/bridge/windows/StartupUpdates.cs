// SPDX-License-Identifier: AGPL-3.0-only
using System.ComponentModel;
using System.Reflection;
using System.Text.RegularExpressions;

internal static partial class Gui
{
    internal static Type RootViewType => T("Views.UI.RootView");

    // Check only whether the persisted field is empty. Never request the
    // decrypted credential from the settings model or export either value.
    internal static bool MirrorUnconfigured() =>
        Optional(Get(Get(Factory,"Root"),"Update"),"MirrorChyanCdk") is null or "";

    // Both verified versions fetch optional contributor pictures while starting
    // a program update or opening its notes. Keep the actual MAA window, links,
    // cached images, preferences and update pipeline. Avoid a burst of separate
    // requests for missing pictures during these two startup paths only.
    internal static void UseCachedStartupAvatars()
    {
        if (SynchronizationContext.Current?.GetType().FullName!="System.Windows.Threading.DispatcherSynchronizationContext")
            return;
        var dialog=Get(T("Helper.Instances"),"VersionUpdateDialogViewModel");
        var type=dialog.GetType();
        if (type.Assembly.GetName().Version is not { Major:6,Minor:23,Build:3 or 4,Revision:0 } ||
            dialog is not INotifyPropertyChanged notes || UpdateSettings is not INotifyPropertyChanged settings ||
            type.GetField("_downloadingAvatars",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null)
                is not HashSet<string> pending ||
            type.GetField("_updateInfo",BindingFlags.Instance|BindingFlags.NonPublic) is not {} body) return;
        bool first=Get(dialog,"IsFirstBootAfterUpdate") is true;
        if (first ? Get(dialog,"DoNotShowUpdate") is true :
            Get(settings,"StartupUpdateCheck") is not true || Get(settings,"IsCheckingForUpdates") is true) return;

        int thread=Environment.CurrentManagedThreadId;
        var held=new List<AASharp.KeyReservation<string>>();
        bool closed=false,checking=false;
        void Reserve()
        {
            if (body.GetValue(dialog) is not string { Length:>0 and <=1048576 } text) return;
            var names=Regex.Matches(text,@"@[-a-zA-Z0-9]+",RegexOptions.NonBacktracking)
                .Select(m=>m.Value[1..]).Distinct(StringComparer.Ordinal).Take(1024);
            held.Add(new(pending,names));
        }
        void Release()
        {
            if (closed) return;
            closed=true;
            notes.PropertyChanged-=Changed;
            settings.PropertyChanged-=Changed;
            foreach (var lease in held) lease.Dispose();
            held.Clear();
        }
        async Task ReleaseLater(bool afterDispatch)
        {
            if (afterDispatch) await Task.Yield();
            else await Task.Delay(TimeSpan.FromSeconds(60));
            Release();
        }
        void Changed(object? sender,PropertyChangedEventArgs args)
        {
            if (closed || thread!=Environment.CurrentManagedThreadId) return;
            try
            {
                // The first-boot flag is cleared just before MAA reads the
                // changelog. Return our keys after that synchronous call.
                if (first && args.PropertyName=="IsFirstBootAfterUpdate") _=ReleaseLater(true);
                else if (!first && args.PropertyName=="IsCheckingForUpdates")
                {
                    checking=Get(settings,"IsCheckingForUpdates") is true;
                    if (checking) Reserve();
                    else Release();
                }
                else if (checking && args.PropertyName=="UpdateInfo") Reserve();
            }
            catch (Exception) { Release(); }
        }
        try
        {
            if (first) Reserve();
            notes.PropertyChanged+=Changed;
            if (!first) settings.PropertyChanged+=Changed;
            _=ReleaseLater(false);
        }
        catch (Exception) { Release(); }
    }

    internal static void PrepareStartupCheck(AASharp.ResourceView view,Action showNotice)
    {
        if (view.Source!="MirrorChyan" || !view.Auto) return;
        var settings=UpdateSettings;
        var bootstrap=T("Main.Bootstrapper");
        var dialog=Get(T("Helper.Instances"),"VersionUpdateDialogViewModel");
        if (settings is not INotifyPropertyChanged model ||
            !view.UseStartupFallback((bool)Get(settings,"StartupUpdateCheck"),MirrorUnconfigured(),
                (bool)Get(dialog,"IsFirstBootAfterUpdate")) ||
            Get(bootstrap,"IsDemoMode") is true || Get(bootstrap,"IsCoreInitSkipped") is true ||
            Get(bootstrap,"IsResourceBroken") is true || Call(dialog,"IsDebugVersion",(object)null!) is true) return;

        // v6.23.3 ShowUpdateOrDownload checks the UI selection for a CDK warning
        // before it begins the program check. Only during this preflight, use the
        // public source in the view model. The setter would persist a preference
        // and cancel credential checks, so leave it and ConfigFactory untouched.
        var field=settings.GetType().GetField("<UpdateSource>k__BackingField",BindingFlags.Instance|BindingFlags.NonPublic);
        if (field==null || !field.FieldType.IsEnum || field.IsInitOnly || field.GetValue(settings) is not { } saved ||
            saved.ToString()!="MirrorChyan") return;
        var temporary=Enum.Parse(field.FieldType,"GitHub");
        bool active=true;
        void Restore(bool checking)
        {
            if (!active) return;
            active=false;
            model.PropertyChanged-=Changed;
            if (!Equals(field.GetValue(settings),temporary)) return;
            field.SetValue(settings,saved);
            if (checking) showNotice();
        }
        void Changed(object? sender,PropertyChangedEventArgs e)
        {
            // IsCheckingForUpdates is raised synchronously before MAA reads
            // the source for either request. Never replace a user's new choice.
            if (e.PropertyName=="IsCheckingForUpdates") Restore(true);
            else if (e.PropertyName is "UpdateSource" or "AutoDownloadUpdatePackage" or "StartupUpdateCheck") Restore(false);
        }
        field.SetValue(settings,temporary);
        try { model.PropertyChanged+=Changed; }
        catch { field.SetValue(settings,saved); throw; }
        _=RestoreIfSkipped();
        async Task RestoreIfSkipped()
        {
            // Integrity repair or an interrupted startup can skip the check.
            await Task.Delay(TimeSpan.FromSeconds(15));
            Restore(false);
        }
    }
}

namespace AASharp
{
    internal static partial class Cli
    {
        internal static bool StartupBound { get; private set; }
        static bool startupSeen,mirrorNotice;

        // WPF runs class handlers before the view model's instance Loaded
        // handler. No dialog hooks, button clicks or foreground-window lookup.
        internal static object BindStartupUpdates()
        {
            try
            {
                if (StartupBound) return true;
                var root=Gui.RootViewType;
                var element=Type.GetType("System.Windows.FrameworkElement, PresentationFramework",true)!;
                object loaded=element.GetField("LoadedEvent")!.GetValue(null)!;
                var handler=Delegate.CreateDelegate((Type)Property(loaded,"HandlerType")!,
                    typeof(Cli).GetMethod(nameof(RootLoaded),BindingFlags.NonPublic|BindingFlags.Static)!);
                var manager=Type.GetType("System.Windows.EventManager, PresentationCore",true)!;
                manager.GetMethods().Single(m=>m.Name=="RegisterClassHandler" && m.GetParameters().Length==3)
                    .Invoke(null,[root,loaded,handler]);
                StartupBound=true;
                var app=Type.GetType("System.Windows.Application, PresentationFramework")!.GetProperty("Current")!.GetValue(null);
                if (app!=null && Property(app,"MainWindow") is object window && root.IsInstanceOfType(window) &&
                    Property(window,"IsLoaded") is true) RootLoaded(window,null);
            }
            catch (Exception) { /* Unknown WPF version. Keep MAA's native startup. */ }
            return true;
        }

        static void RootLoaded(object sender,object? args)
        {
            if (startupSeen || !StartupHook.Managed) return;
            startupSeen=true;
            try { Gui.UseCachedStartupAvatars(); }
            catch (Exception) { /* Unknown upstream version. Keep its native release notes. */ }
            try
            {
                var view=Gui.ResourceStatus();
                BindResourceNotice(view.Auto);
                Gui.PrepareStartupCheck(view,()=>mirrorNotice=true);
                var startup=Gui.ResourceStartup();
                ResourceUpdates.OnStartup(view,startup.Enabled,startup.AfterUpgrade);
            }
            catch (Exception) { /* On upstream API changes retain MAA's native check. */ }
        }
    }
}
