// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    static string? launcherHash;
    static Mutex? hostLease;
    static IDisposable? healthLease;
    internal static (string Folder,string Exe,string Hash)? ManagedLaunch()
    {
#if AASHARP_FIXTURE
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR"))) return null;
#endif
        // Only the AA#-installed MAA and its matching immutable launcher can
        // open the user's control endpoint. Ignore inherited launch paths.
        if (!string.Equals(Environment.ProcessPath,PrivateMaaExe,StringComparison.OrdinalIgnoreCase)) return null;
        string folder=Path.GetDirectoryName(PrivateMaaExe)!;
        var active=InstalledAssistant(new());
        string digest=Str(active,"bridge_sha256");
        if (!Flag(active,"ok") || digest=="" || !ExtensionReady(folder,digest) ||
            !string.Equals(typeof(StartupHook).Assembly.Location,ExtensionPath(folder,digest),StringComparison.OrdinalIgnoreCase)
            || PackageRuntime(folder,folder).Digest!=digest || AppPath()==null) return null;
        return (Dir,Str(active,"path"),Str(active,"sha256"));
    }

    static string AccessFile=>Path.Combine(Dir,"mcp-access.json");
    static bool AccessEnabled()
    {
        try
        {
            return IsRegularLocal(AccessFile) && (!Path.Exists(AccessFile) ||
                Flag(ReadObject(AccessFile,1024),"enabled"));
        }
        catch { return false; }
    }

    static void SaveAccess(bool enabled)
    {
        if (!enabled)
        {
            AllowMcp=false;
            Reviews.Clear();
        }
        Require(IsRegularLocal(AccessFile),"无法保存 MCP 控制选项");
        Atomic(AccessFile,new Obj { ["enabled"]=enabled });
        AllowMcp=enabled;
    }
    // Validate before the hook opens any mailbox, including on Profile restarts.
    internal static bool AcceptMailbox(string folder,bool hosted)
    {
        if (!IsRegularLocal(folder)) return false;
        bool usePrivate=string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),Dir,
            StringComparison.OrdinalIgnoreCase);
        if (!hosted) return !usePrivate;
        return usePrivate && AppPath() is string exe &&
            string.Equals(Environment.ProcessPath,exe,StringComparison.OrdinalIgnoreCase);
    }

    internal static void PrepareHostRestart(ProcessStartInfo start)
    {
        if (!InMaaHost) return;
        start.Environment["MAA_BRIDGE_DIR"]=Dir;
        if (!AllowMcp) start.Environment["AASHARP_CONTROL_DISABLED"]="1";
        start.Environment["AASHARP_HOST_EXE"]=HostLauncher;
        start.Environment["AASHARP_HOST_SHA256"]=launcherHash;
    }

    internal static void RunMaaHost(string launcher,string hash,string? handoff)
    {
        try
        {
            Require(Path.GetFileName(launcher).Equals("aa#.exe",StringComparison.OrdinalIgnoreCase)
                && IsRegularLocal(launcher) && File.Exists(launcher) && BinaryHash(launcher)==hash,
                "AA# launcher verification failed");
            HostLauncher=launcher;
            launcherHash=hash;
            InMaaHost=true;
            AllowMcp=!StartupHook.ControlDisabled && AccessEnabled();
            ShowDesktop=()=>_ = StartupHook.OnUi(() => {
                var app=Type.GetType("System.Windows.Application, PresentationFramework")!.GetProperty("Current")!.GetValue(null);
                var window=Property(app!,"MainWindow")!;
                window.GetType().GetMethod("Show",Type.EmptyTypes)?.Invoke(window,null);
                if (Property(window,"WindowState")?.ToString()=="Minimized")
                    SetProperty(window,"WindowState",Enum.Parse(Property(window,"WindowState")!.GetType(),"Normal"));
                window.GetType().GetMethod("Activate",Type.EmptyTypes)?.Invoke(window,null);
                return true;
            });
            // The bridge already owns windows.lock for this GUI. Keep only a lifetime
            // marker here; an async continuation must never release a thread-owned mutex.
            hostLease=new Mutex(false,DesktopMutexName);
            healthLease=DesktopHealthMarker();
            for (int i=0;i<4;i++) _=Task.Run(()=>ServeDesktop(CancellationToken.None));
            _=AttachHostPage();
            ResumeHostedWorkflow(handoff);
            ReconcileWorker();
        }
        catch(Exception e) { HostError("host",e); }
    }

    // Worker calls stay in this WPF process. The file mailbox remains available
    // for older read-only clients and for acknowledged process transitions.
    static Obj OnHost(Obj payload,string action,string key,double until)
    {
        var request=JsonSerializer.SerializeToElement(payload);
        var answer=StartupHook.OnUi(()=>Now()<until ? Gui.Handle(request)
            : throw new TimeoutException("GUI 操作已过期")).GetAwaiter().GetResult();
        if (answer is Task<object> pending)
            answer=pending.WaitAsync(TimeSpan.FromSeconds(Math.Max(0,until-Now()))).GetAwaiter().GetResult();
        var reply=JsonSerializer.SerializeToNode(answer)!.AsObject();
        Require(Flag(reply,"ok"),Str(reply,"error","GUI 拒绝请求"));
        if (action is "capture_frame" or "start" or "bind_connection")
            Require(Str(reply,"id")==key,"GUI 操作回执 ID 不匹配");
        if (action=="capture_frame" && Now()>=until) throw new TimeoutException("MAA 引擎截图已过期");
        return reply;
    }

    static void HostError(string stage,Exception ex)
    {
        try { File.WriteAllText(Path.Combine(Dir,"host-"+stage+"-error.txt"),ex.GetBaseException().ToString()); }
        catch(Exception) { }
    }
    static async Task AttachHostPage()
    {
        for (int attempt=0;attempt<160;attempt++)
        {
            try
            {
                if (await StartupHook.OnUi(()=>{
                    Gui.ObserveTimersWhenReady();
                    return AttachPage();
                }) is true) return;
            }
            catch(Exception ex) { if (attempt==159) HostError("tab",ex); }
            await Task.Delay(500);
        }
    }

}
