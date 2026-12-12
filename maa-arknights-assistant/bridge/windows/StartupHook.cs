// .NET startup hook for the Windows GUI. No additional MaaCore handle is created.
using System.Collections;
using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Reflection;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

public static class StartupHook
{
    static bool profileRestart;
    internal static string? HandoffToken;
    static string? hostExe,hostHash;
    static string? managedRoot;
    static bool initialized;
    static bool explicitLaunch;
    internal static bool Managed => managedRoot!=null;
    internal static bool ControlDisabled;
    static string? Consume(string name)
    {
        var value=Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name,null);
        return value;
    }
    public static void Initialize()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != "MAA" || initialized) return;
        initialized=true;
        explicitLaunch=Environment.GetEnvironmentVariable("MAA_GUI_BRIDGE")=="1";
        if (!explicitLaunch)
        {
            // In the installed runtime configuration MAA's libloader has
            // already run. Bind before the application starts loading views.
            // Environment-based launches still defer to WaitForGui below.
            try { PrepareInstalledHost(); }
            catch (Exception) { /* If dependencies are not ready, retry after WPF initialization. */ }
            _=WaitForGui();
            return;
        }
        Environment.SetEnvironmentVariable("MAA_GUI_BRIDGE", null);
        profileRestart = Environment.GetEnvironmentVariable("MAA_PROFILE_RESTART")=="1";
        Environment.SetEnvironmentVariable("MAA_PROFILE_RESTART",null);
        if (Consume("MAA_OLD_HOOKS") is string previous)
            Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS",previous);
        // The environment hook runs before MAA's bundled libloader startup hook.
        // Task is available via System.Runtime. The ThreadPool and Thread facades
        // live in externals and cannot be resolved until libloader has run.
        ControlDisabled=Consume("AASHARP_CONTROL_DISABLED")=="1";
        hostExe=Consume("AASHARP_HOST_EXE");
        hostHash=Consume("AASHARP_HOST_SHA256");
        HandoffToken=Consume("AASHARP_PROFILE_HANDOFF");
        _ = WaitForGui();
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void PrepareInstalledHost()
    {
        if (AASharp.Cli.ManagedLaunch() is not { } launch) return;
        (managedRoot,hostExe,hostHash)=launch;
        profileRestart=true;
        AASharp.Cli.BindStartupUpdates();
    }

    static bool mailboxAccepted;
    static async Task WaitForGui()
    {
        try {
            for (int i=0;i<1200;i++) {
                await Task.Delay(150).ConfigureAwait(false);
                // WPF can be mapped before libloader installs its resolver.
                // Wait for the application itself before binding Serve's dependencies.
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) {
                    if (a.GetName().Name!="PresentationFramework") continue;
                    if (a.GetType("System.Windows.Application")?.GetProperty("Current")?.GetValue(null)==null) break;
                    if (!Managed && AASharp.Cli.ManagedLaunch() is { } launch)
                    {
                        (managedRoot,hostExe,hostHash)=launch;
                        if (!explicitLaunch) profileRestart=true; // allow a closing predecessor to release its lock
                    }
                    else if (!Managed && !explicitLaunch) return;
                    await Serve();
                    return;
                }
            }
            throw new TimeoutException("MAA GUI startup timed out");
        }
        catch (Exception e) {
            if (!mailboxAccepted && (!explicitLaunch || hostExe!=null || hostHash!=null)) return;
            try {
                Directory.CreateDirectory(Root);
                var error=e.GetBaseException();
                var detail=error is FileNotFoundException missing ? missing.FileName : error.Message;
                File.WriteAllText(Path.Combine(Root,"bridge-error.txt"),error.GetType().Name+": "+detail);
            }
            catch (Exception) { /* Never take down the GUI on a bridge error. */ }
        }
    }

    static string Root => managedRoot ?? Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".maa-gui-bridge");
    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    static async Task Serve()
    {
        bool hosted=hostExe!=null || hostHash!=null;
        if (hosted && (hostExe==null || hostHash==null)) return;
        if (!AASharp.Cli.AcceptMailbox(Root,hosted)) return;
        mailboxAccepted=true;
        if (Managed && !AASharp.Cli.StartupBound) _=OnUi(AASharp.Cli.BindStartupUpdates);
        Directory.CreateDirectory(Root);
        using var mutex = await Gui.OpenMailbox(Path.Combine(Root, "windows.lock"),profileRestart);
        _ = AttachLabelsWhenReady();
        if (hostExe!=null && hostHash!=null)
            _ = Task.Run(() => AASharp.Cli.RunMaaHost(hostExe,hostHash,Interlocked.Exchange(ref HandoffToken,null)));
        while (true)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(Root, "request-*.json"))
                {
                    string id = Path.GetFileNameWithoutExtension(file)[8..];
                    if (!Regex.IsMatch(id, "^[0-9a-f]{32}$")) continue;
                    string claimed = file + ".claimed";
                    try { File.Move(file, claimed); } catch (IOException) { continue; }
                    object reply;
                    Gui.CloseRequest? close = null;
                    Gui.ProfileSwitch? change = null;
                    double frameExpiry = 0;
                    double requestExpiry=0;
                    try
                    {
                        if (new FileInfo(claimed).Length > 131072) throw new Exception("Request too large");
                        var req = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(claimed));
                        if (req.GetProperty("id").GetString() != id) throw new Exception("Request id mismatch");
                        double until = req.GetProperty("expires").GetDouble();
                        requestExpiry=until;
                        if (until <= Now || until > Now + 120) throw new Exception("Expired request");
                        if (req.GetProperty("action").GetString()=="capture_frame") frameExpiry=until;
                        reply = await OnUi(() => until > Now ? Gui.Handle(req) : throw new Exception("Expired request"));
                        // The official async connection test needs a free WPF dispatcher.
                        if (reply is Task<object> pending)
                            reply = await pending.WaitAsync(TimeSpan.FromSeconds(Math.Max(0,until-Now)));
                        if (reply is Gui.ProfileSwitch switching) {
                            change=switching;
                            reply=new { ok=true,id,pid=Environment.ProcessId,state="restart_requested",profile=switching.Target };
                        } else if (reply is Gui.CloseRequest accepted) {
                            close = accepted;
                            reply = new { ok=true, id, pid=accepted.Pid, state="close_requested" };
                        }
                    }
                    catch (Exception ex) { reply = new { ok = false, error = ex.GetBaseException().Message }; }
                    finally { File.Delete(claimed); }
                    // During cold startup the client may have finished waiting
                    // before WPF dispatched the request. Don't orphan a reply.
                    if (requestExpiry!=0 && requestExpiry<=Now) continue;
                    var path = Path.Combine(Root, $"response-{id}.json");
                    try {
                        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(reply));
                        if (frameExpiry==0 || Now<frameExpiry) File.Move(path + ".tmp", path, true);
                    } finally { File.Delete(path + ".tmp"); }
                    if (frameExpiry!=0) _=ExpireFrameReply(path,frameExpiry);
                    // A normal window close may exit the process before the dispatcher returns.
                    // Publish the acknowledgement first. A cancelled close leaves MAA running.
                    if (close is not null)
                        await OnUi(() => Gui.CloseIfStillIdle(close));
                    if (change is not null)
                        await OnUi(() => Gui.RestartWithProfile(change));
                }
            }
            catch (Exception) { await Task.Delay(500); }
            await Task.Delay(120);
        }
    }

    static async Task ExpireFrameReply(string path,double expires)
    {
        // Normally rpc consumes and deletes the reply. Don't leave an account screen
        // behind when the reader exits early or times out during the transfer.
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(0,expires-Now))).ConfigureAwait(false);
        for (int i=0;i<4;i++) {
            try { File.Delete(path); return; } catch(IOException) { await Task.Delay(100); }
        }
    }

    // The application exists before the root XAML namescope and its view model.
    // Retry only during startup; subsequent title changes use PropertyChanged.
    static async Task AttachLabelsWhenReady()
    {
        for (int i=0;i<180;i++) {
            try { if ((bool)await OnUi(InjectionLabel.Attach)) return; }
            catch (Exception) { /* The root window may not exist yet. */ }
            await Task.Delay(500);
        }
    }

    internal static Task<object> OnUi(Func<object> action)
    {
        var app = Type.GetType("System.Windows.Application, PresentationFramework")?.GetProperty("Current")?.GetValue(null)
                  ?? throw new Exception("MAA GUI 尚未就绪");
        object dispatcher = Gui.Get(app, "Dispatcher");
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action body = () => { try { done.TrySetResult(action()); } catch (Exception e) { done.TrySetException(e); } };
        dispatcher.GetType().GetMethod("InvokeAsync", [typeof(Action)])!.Invoke(dispatcher, [body]);
        return done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}

// All identifiers here refer to the v6.23.3 RootView/NotifyIcon XAML bindings.
// Only the view model and tooltip are changed in memory. Never persist an MAA preference.
internal static class InjectionLabel
{
    const string Brand = "with AA#";
    const string TitleBrand = "MAA " + Brand;
    const string LegacyMarker = "(已注入)";
    static INotifyPropertyChanged? model;

    static object? Property(object? owner,string name) =>
        owner?.GetType().GetProperty(name)?.GetValue(owner);
    static object? Window() =>
        Property(Type.GetType("System.Windows.Application, PresentationFramework")?.GetProperty("Current")?.GetValue(null),"MainWindow");
    static object? FindName(object? obj,string name) =>
        obj?.GetType().GetMethod("FindName",[typeof(string)])?.Invoke(obj,[name]);
    static object? Tray(object? window) => FindName(FindName(window,"NotifyIcon"),"notifyIcon");
    static bool BrandedTitle(object? value) => value is string s &&
        (s==TitleBrand || s.StartsWith(TitleBrand+" ",StringComparison.Ordinal));
    static bool BrandedTray(object? value) => value is string s &&
        (s==Brand || s.EndsWith(" "+Brand,StringComparison.Ordinal));
    static string WithoutLegacyMarker(string value) {
        while (value.EndsWith(LegacyMarker,StringComparison.Ordinal))
            value=value[..^LegacyMarker.Length].TrimEnd();
        return value;
    }
    static string FormatTitle(string value) {
        value=WithoutLegacyMarker(value);
        if (BrandedTitle(value)) return value;
        // Upstream builds "[custom prefix - ]MAA (profile) - version - device ...".
        // Move a custom prefix after our heading, preserving all the remaining fields.
        var title=Regex.Match(value,@"^(?:(.+?) - )?MAA(?= |$)");
        if (title.Success)
            return TitleBrand+(title.Groups[1].Success ? " - "+title.Groups[1].Value : "")+value[title.Length..];
        return value.Length==0 ? TitleBrand : TitleBrand+" "+value;
    }
    static string FormatTray(string value) {
        value=WithoutLegacyMarker(value);
        return BrandedTray(value) ? value : value.Length==0 ? Brand : value+" "+Brand;
    }
    static void Apply(object? owner,string name,Func<string,string> format) {
        var prop=owner?.GetType().GetProperty(name);
        if (prop?.CanWrite==true && prop.GetValue(owner) is string value) {
            var formatted=format(value);
            if (formatted!=value) prop.SetValue(owner,formatted);
        }
    }
    static async void TitleChanged(object? sender,PropertyChangedEventArgs e) {
        if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName!="WindowTitle") return;
        try {
            await StartupHook.OnUi(() => {
                if (ReferenceEquals(model,sender)) Apply(model,"WindowTitle",FormatTitle);
                return true;
            });
        } catch (Exception) { /* The GUI may be shutting down. */ }
    }
    public static object Attach() {
        var window=Window();
        var next=Property(window,"DataContext") as INotifyPropertyChanged;
        if (next?.GetType().GetProperty("WindowTitle")?.CanWrite!=true) return false;
        if (!ReferenceEquals(model,next)) {
            if (model!=null) model.PropertyChanged-=TitleChanged;
            model=next;
            model.PropertyChanged+=TitleChanged;
        }
        Apply(model,"WindowTitle",FormatTitle);
        var tray=Tray(window);
        Apply(tray,"Text",FormatTray);
        return BrandedTitle(Property(window,"Title")) && BrandedTray(Property(tray,"Text"));
    }
    public static object Status() {
        try {
            var owner=Window();
            return new {window=BrandedTitle(Property(owner,"Title")),tray=BrandedTray(Property(Tray(owner),"Text"))};
        } catch (Exception) { return new {window=false,tray=false}; }
    }
}

internal static partial class Gui
{
    // Bind named GUI members only. No unrelated settings or native handles cross the bridge.
    static Type T(string s) => Assembly.GetEntryAssembly()!.GetType("MaaWpfGui." + s, true)!;
    static Type Factory => T("Configuration.Factory.ConfigFactory");
    static object Current => Get(Factory, "CurrentConfig");
    static object Queue => Get(T("Helper.Instances"), "TaskQueueViewModel");
    static object State => Get(T("States.RunningState"), "Instance");
    static object Settings => Get(Current, "Gui");
    static object Runtime => Get(Settings, "RuntimeSettings");
    static object Connect => Get(Settings, "ConnectSettings");
    static object Startup => Get(Settings, "StartUpSettings");
    static object[] Items(object cfg) => ((IEnumerable)Get(cfg, "TaskQueue")).Cast<object>().ToArray();
    static string Kind(object item) => Regex.Replace(item.GetType().Name, "Task$", "");
    static bool Enabled(object item) => (bool)Call(Queue.GetType(), "IsTaskEnable", item)!;
    static bool Idle => (bool)Call(State, "CanInterrupt")!;
    internal sealed record CloseRequest(int Pid, object Window, double Expires);
    static object MainWindow() {
        var app=Get(Type.GetType("System.Windows.Application, PresentationFramework",true)!, "Current");
        return Get(app,"MainWindow");
    }
    internal static bool CloseIfStillIdle(CloseRequest req) {
        if (req.Pid != Environment.ProcessId ||
            DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0 >= req.Expires ||
            !Idle || busy || AASharp.Cli.ApplyingResources || !ReferenceEquals(MainWindow(),req.Window)) return false;
        Call(req.Window,"Close");
        return true;
    }
    static string Client => Get(Runtime, "ClientType").ToString() switch {
        "EN" => "YoStarEN", "JP" => "YoStarJP", "KR" => "YoStarKR", "Txwy" => "txwy", var x => x! };
    static bool Pc => (bool)Get(Get(T("ViewModels.UI.SettingsViewModel"), "ConnectSettings"), "IsPCConnectConfig");
    static PropertyInfo Property(object o, string name) => (o as Type ?? o.GetType()).GetProperty(name)
        ?? throw new Exception("MAA 版本缺少属性 " + name);
    static object? Optional(object o, string name) => Property(o,name).GetValue(o is Type ? null : o);
    public static object Get(object o, string name) => Optional(o,name) ?? throw new Exception("MAA 尚未就绪 " + name);
    static object? Call(object o, string method, params object[] args)
    {
        var m = (o as Type ?? o.GetType()).GetMethods().Single(x => x.Name == method && x.GetParameters().Length == args.Length);
        return m.Invoke(o is Type ? null : o, args);
    }
    static object One(object cfg, string type) {
        var items = Items(cfg).Where(x => Kind(x) == type).ToArray();
        return items.Length == 1 ? items[0] : throw new Exception(type + " 缺失或有多项，请在 GUI 中明确这条任务");
    }
    static readonly Dictionary<string,string[]> Fields = new() {
        ["StartUp"] = ["AccountName","AccountSwitchEnabled"],
        ["Fight"] = ["StagePlan","EnableTimesLimit","TimesLimit","UseMedicine","MedicineCount","UseExpiringMedicine","MedicineExpireDays","UseExpireMedicineForActivity","UseStone","StoneCount","Series","EnableTargetDrop","DropId","DropCount","UseWeeklySchedule","UseOptionalStage","UseCustomAnnihilation"],
        ["Recruit"] = ["MaxTimes","UseExpedited","RefreshLevel3","ForceRefresh","Level3RecruitmentPermitReserveEnabled","Level3RecruitmentPermitReserve","Level3Choose","Level4Choose","Level5Choose","Level6Choose"],
        ["Infrast"] = ["DormThreshold","DormTrustEnabled","UsesOfDrones","SendClue","ReceptionClueExchange","OriginiumShardAutoReplenishment","ContinueTraining"],
        ["Mall"] = ["Shopping","CreditFight","VisitFriends","FirstList","BlackList","OnlyBuyDiscount","ReserveMaxCredit","ShoppingIgnoreBlackListWhenFull"],
        ["Award"] = ["Award","Mail","SignInEvent","Orundum","Mining","FreeGacha"],
        ["Roguelike"] = ["StartCount","Investment","InvestCount","Difficulty","Squad","Roles"]
    };
    static string[] Hazards()
    {
        var h = new List<string>();
        foreach (var k in new[]{"PreRunScript","PostRunScript"})
            if (!string.IsNullOrWhiteSpace((string)Get(Runtime,k))) h.Add(k);
        var post = Get(Queue,"PostActionSetting");
        foreach (var k in new[]{"Shutdown","Hibernate","Sleep","ExitArknights","ExitSelf","ExitEmulator","ExitPCClient","LockScreen","BackToAndroidHome"})
            if ((bool)Get(post,k)) h.Add(k);
        return h.ToArray();
    }

    static string runId = "", runState = "idle", reason = "";
    static bool busy;
    static bool testingCapture;
    static string? observed;
    static Delegate Subscribe(object proxy, EventInfo ev)
    {
        var signature=ev.EventHandlerType!;
        var args=signature.GetMethod("Invoke")!.GetParameters().Select(x=>Expression.Parameter(x.ParameterType)).ToArray();
        Action<object?> handler=msg=>{
            if (msg==null || Optional(msg,"What")?.ToString()!="AccountSwitch") return;
            var body=Optional(msg,"Details");
            if (body==null) return;
            var name=body.GetType().GetProperty("Item",[typeof(string)])?.GetValue(body,["account_name"]);
            observed=name?.ToString() ?? "";
        };
        var callback=Expression.Lambda(signature,Expression.Invoke(Expression.Constant(handler),Expression.Convert(args[1],typeof(object))),args).Compile();
        ev.AddEventHandler(proxy,callback);
        return callback;
    }
    static string[] evidence = [];
    // Config is the active WPF profile. ScreencapMethod is the last native callback
    // observed by WPF and is not proof that a new screenshot was taken.
    static object MuMuCapture()
    {
        static object? Read(object? obj, string name) =>
            (obj as Type ?? obj?.GetType())?.GetProperty(name)?.GetValue(obj is Type ? null : obj);
        var connect = Connect;
        var profile = Read(connect, "Config")?.ToString();
        var extra = Read(Read(connect, "Extras"), "Mumu12");
        var path = Read(extra, "EmulatorPath") as string;
        var connected = Read(Read(T("Helper.Instances"), "AsstProxy"), "Connected") as bool?;
        var method = Read(Get(T("ViewModels.UI.SettingsViewModel"), "ConnectSettings"), "ScreencapMethod") as string;
        return new {
            profile, preset_active = profile == null ? (bool?)null : profile == "MuMuEmulator12",
            enabled = Read(extra, "IsEnabled") as bool?, install_path_set = path == null ? (bool?)null : !string.IsNullOrWhiteSpace(path),
            bridge_connection = Read(extra, "EnableBridgeConnection") as bool?,
            // WPF passes this index to MaaCore only with EnableBridgeConnection.
            configured_index = Read(extra, "InstanceIndex") as int?, touch_mode = Read(connect, "TouchMode")?.ToString(),
            connected, reported_method = connected == true && !string.IsNullOrWhiteSpace(method) ? method : null
        };
    }
    static async Task<object> CaptureTest(JsonElement req)
    {
        if (!req.TryGetProperty("pid",out var pid) || !pid.TryGetInt32(out int targetPid) || targetPid!=Environment.ProcessId)
            throw new Exception("截图测试需要明确的当前 MAA 进程");
        var vm=Get(T("ViewModels.UI.SettingsViewModel"),"ConnectSettings");
        var profile=Get(Connect,"Config").ToString();
        var address=(string)Get(Connect,"Address");
        var local=Regex.Match(address,@"^(?:127\.0\.0\.1|localhost):([0-9]{1,5})\z",RegexOptions.IgnoreCase);
        if (Pc || profile is not ("MuMuEmulator12" or "General") ||
            (bool)Get(Connect,"AutoDetect") || (bool)Get(Connect,"AlwaysAutoDetect") ||
            (bool)Get(vm,"AutoDetectConnection") || (bool)Get(vm,"AlwaysAutoDetectConnection") ||
            Get(vm,"ConnectConfig").ToString()!=profile || !Equals(Get(vm,"ConnectAddress"),address) ||
            !req.TryGetProperty("address",out var target) || target.GetString()!=address ||
            !local.Success || !int.TryParse(local.Groups[1].Value,out int port) || port is <1 or >65535)
            throw new Exception("截图测试需要已固定的本机 ADB 地址和 MuMuEmulator12 或 General 连接配置，不会修改当前设置");
        // A reconnect destroys the previous controller. Its release command may
        // kill the shared ADB server if this option is on.
        if ((bool)Get(Connect,"KillAdbOnExit") || (bool)Get(vm,"KillAdbOnExit"))
            throw new Exception("当前 MAA 可能在重连时关闭共享 ADB 服务，已跳过自动截图测试");
        if (profile=="MuMuEmulator12" &&
            ((bool)Get(Get(Get(Connect,"Extras"),"Mumu12"),"EnableBridgeConnection") ||
             (bool)Get(Get(vm,"ExtraConfig"),"EnableBridgeConnection")))
            throw new Exception("当前 MuMu 显式桥接索引可以覆盖 ADB 目标，已跳过自动截图测试");
        var proxy=Get(T("Helper.Instances"),"AsstProxy");
        var method=Property(vm,"ScreencapMethod");
        var oldFrame=Optional(vm,"TestLinkImage");
        // This GUI result is set only by the native FastestWayToScreencap callback.
        // It is transient (not a preference) and is not reset by MAA on reconnect.
        method.SetValue(vm,"");
        busy=true;
        testingCapture=true;
        try {
            await (Task)Call(vm,"TestLinkAndGetImage")!;
            var frame=Optional(vm,"TestLinkImage");
            var selected=method.GetValue(vm) as string;
            if (Get(proxy,"Connected") is not true || frame==null || ReferenceEquals(frame,oldFrame) ||
                Get(frame,"PixelWidth") is not int width || width<=0 ||
                Get(frame,"PixelHeight") is not int height || height<=0 ||
                string.IsNullOrWhiteSpace(selected) || !Regex.IsMatch(selected,@"^[A-Za-z][A-Za-z0-9_]{0,63}\z") ||
                !Equals(Get(Connect,"Address"),address) || Get(Connect,"Config").ToString()!=profile)
                throw new Exception("MAA 本次测试未同时确认目标连接、新截图和原生截图方式");
            return new { ok=true, pid=Environment.ProcessId, address, profile, width, height, method=selected,
                enhanced=selected=="MumuExtras" };
        }
        finally { testingCapture=false; busy=false; }
    }

    const BindingFlags InstancePrivate=BindingFlags.Instance|BindingFlags.NonPublic;
    const BindingFlags ServiceStatic=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    const int MaxFrameBytes=16*1024*1024;
    static object FrameSettings(string address,string client)
    {
        var vm=Get(T("ViewModels.UI.SettingsViewModel"),"ConnectSettings");
        if (Pc || !Idle || Client!=client || string.IsNullOrWhiteSpace(address) ||
            !Equals(Get(Connect,"Address"),address) || !Equals(Get(vm,"ConnectAddress"),address) ||
            string.IsNullOrWhiteSpace((string)Get(Connect,"AdbPath")) || !Equals(Get(Connect,"AdbPath"),Get(vm,"AdbPath")) ||
            Get(Connect,"Config").ToString()!=Get(vm,"ConnectConfig").ToString())
            throw new Exception("MAA 已切换客户端、连接配置或设备，未读取画面");
        return vm;
    }
    static nint FrameHandle(object proxy,string address,string client)
    {
        var vm=FrameSettings(address,client);
        string? ConnectedValue(string key)=>proxy.GetType().GetField(key,InstancePrivate)?.GetValue(proxy) as string;
        if (Get(proxy,"Connected") is not true || ConnectedValue("_connectedAddress")!=address ||
            ConnectedValue("_connectedAdb")!=(string)Get(vm,"AdbPath"))
            throw new Exception("MAA 尚未连接指定设备，或连接已改变。请核对 GUI 的连接与截图测试");
        if (proxy.GetType().GetMethod("GetHandle",InstancePrivate,Type.EmptyTypes)?.Invoke(proxy,null)
            is not nint handle || handle==0) throw new Exception("当前 MAA 版本未提供可用的引擎截图句柄");
        return handle;
    }
    static async Task<object> CaptureConnect(JsonElement req)
    {
        if (!req.TryGetProperty("pid",out var pid) || !pid.TryGetInt32(out int p) || p!=Environment.ProcessId)
            throw new Exception("引擎连接需要当前 MAA 的进程 ID");
        string address=req.GetProperty("address").GetString()!,client=req.GetProperty("client").GetString()!;
        var vm=FrameSettings(address,client);
        var proxy=Get(T("Helper.Instances"),"AsstProxy");
        if (Get(proxy,"Connected") is not true) {
            if ((bool)Get(vm,"AutoDetectConnection") || (bool)Get(vm,"AlwaysAutoDetectConnection") ||
                (bool)Get(Connect,"AutoDetect") || (bool)Get(Connect,"AlwaysAutoDetect") ||
                (bool)Get(Connect,"KillAdbOnExit") || (bool)Get(vm,"KillAdbOnExit") ||
                (Get(Connect,"Config").ToString()=="MuMuEmulator12" &&
                 ((bool)Get(Get(Get(Connect,"Extras"),"Mumu12"),"EnableBridgeConnection") ||
                  (bool)Get(Get(vm,"ExtraConfig"),"EnableBridgeConnection"))))
                throw new Exception("首次自动连接需要固定的 ADB 目标，且不能关闭共享 ADB 或指定覆盖目标的 MuMu 桥接索引。可先在 MAA 内连接");
            // Follow WPF's own connection test: reserve the GUI, then connect off the
            // dispatcher so the Connected callback can update the active address.
            Call(State,"SetIdle",false,"MaaGuiBridge");
            busy=true;
            testingCapture=true;
            try {
                if (!await Task.Run(()=>Call(proxy,"AsstConnect",new object[]{""}) is true))
                    throw new Exception("MAA 未能连接已选设备，请检查 GUI 连接设置");
            } finally {
                testingCapture=false;
                busy=false;
                Call(State,"SetIdle",true,"MaaGuiBridge");
            }
        }
        FrameHandle(proxy,address,client);
        return new {ok=true,pid=p,address,client};
    }

    // The WPF fresh-image helper discards the native completion result and then reads
    // the cache, even if capture failed. Keep the call ID and require its own receipt
    // before returning the core's PNG. The WPF dispatcher remains free while waiting.
    static async Task ConfirmFrame(FileStream log,int callId,double expires)
    {
        string marker=" Assistant::append_callback | AsyncCallInfo ";
        string pid=$"[Px{Environment.ProcessId}][Tx";
        string pending="";
        var buffer=new byte[8192];
        while (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0<expires) {
            int size=await log.ReadAsync(buffer).ConfigureAwait(false);
            if (size==0) { await Task.Delay(30).ConfigureAwait(false); continue; }
            string[] lines=(pending+Encoding.UTF8.GetString(buffer,0,size)).Split('\n');
            pending=lines[^1].Length<=16384 ? lines[^1] : "";
            foreach(var line in lines[..^1]) {
                int pos=line.IndexOf(marker,StringComparison.Ordinal);
                if (pos<0 || !line[..pos].Contains(pid,StringComparison.Ordinal)) continue;
                using var parsed=JsonDocument.Parse(line[(pos+marker.Length)..]);
                var msg=parsed.RootElement;
                if (msg.GetProperty("what").GetString()!="Screencap" ||
                    msg.GetProperty("async_call_id").GetInt32()!=callId) continue;
                if (msg.GetProperty("details").GetProperty("ret").ValueKind==JsonValueKind.True) return;
                throw new Exception("MaaCore 本次截图失败，已丢弃旧画面");
            }
        }
        throw new Exception("未收到本次 MaaCore 截图成功回执，已丢弃旧画面");
    }
    private unsafe delegate ulong GetPng(nint handle,byte* buffer,ulong size);
    static unsafe byte[] CorePng(Type service,nint handle)
    {
        var read=service.GetMethod("AsstGetImage",ServiceStatic,[typeof(nint),typeof(byte*),typeof(ulong)])?
            .CreateDelegate<GetPng>() ?? throw new Exception("MAA 版本不支持导出 MaaCore PNG");
        byte[] buffer=ArrayPool<byte>.Shared.Rent(MaxFrameBytes);
        try {
            ulong size;
            fixed (byte* ptr=buffer) size=read(handle,ptr,MaxFrameBytes);
            if (size<33 || size>MaxFrameBytes || !buffer.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
                !buffer.AsSpan(12,4).SequenceEqual("IHDR"u8)) throw new Exception("MaaCore 未返回有效 PNG 截图");
            return buffer[..(int)size];
        } finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
    }
    static async Task<object> CaptureFrame(JsonElement req)
    {
        if (!req.TryGetProperty("pid",out var pid) || !pid.TryGetInt32(out int p) || p!=Environment.ProcessId)
            throw new Exception("引擎截图需要当前 MAA 的进程 ID");
        string id=req.GetProperty("id").GetString()!, address=req.GetProperty("address").GetString()!,
            client=req.GetProperty("client").GetString()!;
        var proxy=Get(T("Helper.Instances"),"AsstProxy");
        var service=T("Services.MaaService");
        var handle=FrameHandle(proxy,address,client);
        var capture=service.GetMethod("AsstAsyncScreencap",ServiceStatic,[typeof(nint),typeof(bool)])?
            .CreateDelegate<Func<nint,bool,int>>() ?? throw new Exception("MAA 版本不支持请求 MaaCore 截图");
        busy=true;
        testingCapture=true;
        try {
            using var log=new FileStream(Path.Combine(AppContext.BaseDirectory,"debug","asst.log"),
                FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            log.Seek(0,SeekOrigin.End);
            int callId=capture(handle,false);
            if (callId<=0) throw new Exception("MaaCore 未受理截图请求");
            double expires=req.GetProperty("expires").GetDouble();
            await ConfirmFrame(log,callId,expires-0.25).ConfigureAwait(false);
            return await StartupHook.OnUi(()=> {
                if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()/1000.0>=expires ||
                    FrameHandle(proxy,address,client)!=handle) throw new Exception("引擎截图已过期或目标已改变");
                var png=CorePng(service,handle);
                int width=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16,4)),
                    height=BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20,4));
                if (width is <1 or >8192 || height is <1 or >8192 || (long)width*height>16777216)
                    throw new Exception("MaaCore 截图尺寸无效");
                return new {ok=true,id,pid=p,address,client,width,height,png};
            }).ConfigureAwait(false);
        } finally { await StartupHook.OnUi(()=>{ testingCapture=false; busy=false; return true; }); }
    }
    static object Snapshot()
    {
        var rows = ((IEnumerable)Get(Queue,"TaskItemViewModels")).Cast<object>().ToArray();
        var tasks = Items(Current).Select((item,index) => {
            string kind = Kind(item);
            var values = Fields.GetValueOrDefault(kind, []).Append("IsEnable").ToDictionary(key => key, key => Optional(item,key));
            string status=index<rows.Length ? Get(rows[index],"StatusDisplay").ToString()! : "Refreshing";
            return new { type=kind, enabled=Enabled(item), settings=values, index, status };
        }).ToArray();
        var logs = ((IEnumerable)Get(Queue,"LogItemViewModels")).Cast<object>().TakeLast(18)
            .Select(x => x.GetType().GetProperty("Content")?.GetValue(x)?.ToString() ?? "")
            .Select(s => s[..Math.Min(400,s.Length)]).ToArray();
        string adb = (string)Get(Connect,"AdbPath");

        string dir = AppContext.BaseDirectory;
        return new { ok=true, platform="windows", pid=Environment.ProcessId, idle=Idle && !busy,
            resource_update=AASharp.Cli.ResourceReport(),
            injected_label=InjectionLabel.Status(),
            profile=Get(Get(Factory,"Root"),"Current"), client=Client, connection=Pc ? "PC":"adb",
            adb=string.IsNullOrWhiteSpace(adb) ? "" : Path.GetFullPath(adb,dir), address=Get(Connect,"Address"), maa_dir=dir,
            emulator=Get(Startup,"EmulatorPath"), auto_detect=Get(Connect,"AlwaysAutoDetect"), detect_once=Get(Connect,"AutoDetect"),
            connection_api=1, queue_selection=1, mumu_direct_enable=true, configured_adb=adb,
            mumu_capture=MuMuCapture(), tasks, hazards=Hazards(), logs, run=new { id=runId,state=runState,reason,evidence } };
    }

    record Edit(object Item, PropertyInfo Field, object? Before, object? Value);
    static List<Edit> Patch(JsonElement changes)
    {
        var edits = new List<Edit>();
        foreach (var pair in changes.EnumerateObject())
        {
            var parts=pair.Name.Split('.');
            if (parts.Length != 2 || !Fields.TryGetValue(parts[0],out var allowed) ||
                (parts[1]!="IsEnable" && !allowed.Contains(parts[1]))) throw new Exception("不支持 " + pair.Name);
            var item=One(Current,parts[0]); var prop=Property(item,parts[1]);
            var value=JsonSerializer.Deserialize(pair.Value.GetRawText(),prop.PropertyType) ?? throw new Exception("参数不能为空");
            if (value is int n && (n < 0 || n > 1000000 || (parts[1]=="DormThreshold" && n>100)
                || (parts[1] is "TimesLimit" or "StartCount" or "MaxTimes" && n==0))) throw new Exception("超出范围 " + pair.Name);
            if (value is string s && (s.Length>512 || s.Any(char.IsControl))) throw new Exception("文本参数无效");
            edits.Add(new Edit(item,prop,prop.GetValue(item),value));
        }
        return edits;
    }
    static void Apply(List<Edit> edits)
    {
        try {
            foreach (var e in edits) e.Field.SetValue(e.Item,e.Value);
            foreach (var e in edits)
                if (JsonSerializer.Serialize(e.Field.GetValue(e.Item)) != JsonSerializer.Serialize(e.Value))
                    throw new Exception("MAA 未接受修改 " + e.Field.Name);
        }
        catch { Restore(edits); throw; }
    }
    static void Restore(List<Edit> edits)
    {
        foreach (var e in edits.AsEnumerable().Reverse())
            if (JsonSerializer.Serialize(e.Field.GetValue(e.Item)) == JsonSerializer.Serialize(e.Value))
                e.Field.SetValue(e.Item,e.Before);
    }
    static void Configure(List<Edit> edits)
    {
        var list=Items(Current);
        var rows=((IEnumerable)Get(Queue,"TaskItemViewModels")).Cast<object>().ToArray();
        if (rows.Length!=list.Length) throw new Exception("GUI 任务正在刷新");
        var active=Optional(T("Models.TaskSettingVisibilityInfo"),"CurrentTask");
        // The checkbox has its own cached nullable value in TaskItemViewModel.
        foreach (var edit in edits.ToArray()) {
            if (edit.Field.Name!="IsEnable") continue;
            var row=rows[Array.IndexOf(list,edit.Item)];
            edits.Add(new Edit(row,Property(row,"IsEnable"),Optional(row,"IsEnable"),edit.Value));
        }
        Apply(edits);
        try {
            if (active!=null && edits.Any(e=>ReferenceEquals(e.Item,active))) Call(Queue,"RefreshTaskModel",active);
        } catch { Restore(edits); throw; }
    }
    static void CheckSwitch()
    {
        if (Pc || Client is not ("Official" or "Bilibili" or "txwy" or "YoStarKR"))
            throw new Exception("此客户端或连接方式不支持切换账号");
        One(Current,"StartUp");
    }
    static object Sync(string[] names)
    {
        CheckSwitch();
        if (names.Length is <1 or >100 || names.Distinct().Count()!=names.Length ||
            names.Any(n => string.IsNullOrWhiteSpace(n) || n.Length>128 || n.Any(char.IsControl))) throw new Exception("账号列表无效");
        var root=Get(Factory,"Root"); var profiles=Get(root,"Configurations");
        var created=new List<string>();
        try {
            foreach (var n in names) {
                string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Client+"\n"+n)))[..12];
                string key="MAA-"+Client+"-"+hash;
                bool exists=(bool)Call(Factory,"ConfigurationExists",key)!;
                if (!exists) {
                    if (!(bool)Call(Factory,"AddConfiguration",key,Get(root,"Current"))!) throw new Exception("无法创建 MAA 配置");
                    created.Add(key);
                }
                var cfg=Property(profiles,"Item").GetValue(profiles,[key])!;
                var wake=One(cfg,"StartUp");
                if (!exists) {
                    Property(wake,"AccountName").SetValue(wake,n);
                    Property(wake,"AccountSwitchEnabled").SetValue(wake,true);
                    Property(wake,"IsEnable").SetValue(wake,true);
                    Property(Get(Get(cfg,"Gui"),"StartUpSettings"),"RunDirectly").SetValue(Get(Get(cfg,"Gui"),"StartUpSettings"),false);
                }
                if ((string)Get(wake,"AccountName")!=n || Optional(wake,"AccountSwitchEnabled") is not true)
                    throw new Exception("已有同名配置被手动修改，未覆盖 " + key);
            }
        } catch { foreach (var k in created) Call(Factory,"DeleteConfiguration",k); throw; }
        return new {ok=true,count=names.Length,created};
    }

    // MaaCore sends AllTasksCompleted before its worker returns to idle. Appending
    // tasks during that interval can feed the old worker or make AsstStart fail.
    static async Task WaitForCoreIdle(object proxy)
    {
        long deadline=Environment.TickCount64+15000;
        while ((bool)Call(proxy,"AsstRunning")!) {
            if (Environment.TickCount64>=deadline) throw new Exception("MaaCore 尚未结束上一批任务，已暂停队列");
            await Task.Delay(100);
        }
        if (!Idle) throw new Exception("等待 MaaCore 收尾期间 GUI 已开始其他任务");
    }

    static async Task Run(string mode, object[] selected, List<Edit> changes)
    {
        busy=true;runState="running";reason="";evidence=[];
        try {
            var q=Queue;
            var list=Items(Current);
            var rows=((IEnumerable)Get(q,"TaskItemViewModels")).Cast<object>().ToArray();
            if (rows.Length!=list.Length) throw new Exception("GUI 任务正在刷新");
            // AllTasksCompleted clears TaskIds and CompletedChainCount. StatusDisplay survives.
            var tracked=selected.Select(x => rows[Array.IndexOf(list,x)]).ToArray();
            var proxy=Get(T("Helper.Instances"),"AsstProxy");
            await WaitForCoreIdle(proxy);
            if (runState=="stopping") {runState="stopped";return;}
            EventInfo? ev=null;
            Delegate? watcher=null;
            observed=null;
            if (mode is "switch" or "remaining") {
                if ((bool)Get(Connect,"AlwaysAutoDetect")) throw new Exception("多账号需要固定设备");
                var vm=Get(T("ViewModels.UI.SettingsViewModel"),"ConnectSettings");
                if ((bool)Get(vm,"AutoDetectConnection"))
                    changes.Add(new Edit(vm,Property(vm,"AutoDetectConnection"),true,false));
            }
            Apply(changes);
            try {
                if (mode=="switch") {
                    ev=proxy.GetType().GetEvent("AsstSubTaskMsgEvent")!;
                    watcher=Subscribe(proxy,ev);
                }
                var typed=Array.CreateInstance(T("Configuration.Single.MaaTask.BaseTask"),selected.Length);
                Array.Copy(selected,typed,selected.Length);
                var started=(Task)Call(q,"LinkStartWithTasks",(object)typed)!;
                bool began=!(bool)Get(State,"Idle");
                await started;
                if (!began) throw new Exception("GUI 拒绝启动，请查看版本、连接及 GUI 日志");
                while (!Idle) await Task.Delay(250);
                await WaitForCoreIdle(proxy);
                evidence=tracked.Select((x,i)=> Kind(selected[i])+":"+Get(x,"StatusDisplay")).ToArray();
                if (runState=="stopping") runState="stopped";
                else if (mode=="switch" && observed!=null && !observed.Contains((string)Get(selected[0],"AccountName"))) {
                    runState="failed"; reason="切号回调与预期账号不符";
                }
                else if (evidence.Any(x=>x.EndsWith(":Error"))) runState="failed";
                else if (evidence.All(x=>x.EndsWith(":Completed"))) runState="completed";
                else {runState="unverified"; reason="部分任务被跳过、手动停止或没有完成回调"; }
            } finally {
                if (watcher!=null) ev!.RemoveEventHandler(proxy,watcher);
                Restore(changes);
            }
        } catch(Exception e) {runState="failed"; reason=e.GetBaseException().Message;}
        finally {busy=false;}
    }

    public static object Handle(JsonElement req)
    {
        string action=req.GetProperty("action").GetString()!;
        if (action=="status") return Snapshot();
        if (req.TryGetProperty("pid",out var pid) && pid.GetInt32()!=Environment.ProcessId) throw new Exception("MAA 实例已变更");
        if (action=="profiles") return Profiles(req);
        if (action=="schedule") return ReadTimers();
        if (action=="stop") {
            if (req.TryGetProperty("expected_receipt",out var receipt) &&
                (!busy || runState!="running" || runId!=receipt.GetString()))
                throw new Exception("原任务已结束或被接替，未停止其他操作");
            if (testingCapture) throw new Exception("正在测试截图，没有可停止的游戏任务");
            if (busy) runState="stopping";
            if (!(bool)Get(State,"Idle")) _=(Task)Call(Queue,"StopManuallyAsync")!;
            return new {ok=true};
        }
        if (!Idle || busy) throw new Exception("GUI 正忙，不能覆盖当前操作");
        if (action is "shutdown" or "switch_profile" && AASharp.Cli.ApplyingResources)
            throw new Exception("MAA 正在更新游戏资源，请在加载完成后再关闭或切换配置");
        if (action=="bind_connection") return BindConnection(req);
        if (action=="switch_profile") return PrepareProfileSwitch(req);
        if (action=="capture_connect") return CaptureConnect(req);
        if (action=="capture_frame") return CaptureFrame(req);
        if (action=="capture_test") return CaptureTest(req);
        if (action=="shutdown") {
            if (pid.ValueKind != JsonValueKind.Number) throw new Exception("关闭 MAA 需要明确的目标 PID");
            return new CloseRequest(pid.GetInt32(),MainWindow(),req.GetProperty("expires").GetDouble());
        }
        if (action=="sync") {
            if (req.TryGetProperty("expected_profile",out var expected) &&
                (expected.GetString()!=ActiveProfile || req.GetProperty("client").GetString()!=Client ||
                 req.GetProperty("address").GetString()!=(string)Get(Connect,"Address")))
                throw new Exception("配置、设备或客户端已改变，未写入登录目标");
            return Sync(req.GetProperty("accounts").Deserialize<string[]>()!);
        }
        if (action=="emulator") {
            if (Pc || !File.Exists((string)Get(Startup,"EmulatorPath"))) throw new Exception("请先在 GUI 设置有效的模拟器路径");
            var launcher=Get(T("ViewModels.UI.SettingsViewModel"),"StartSettings");
            _=Task.Run(()=>Call(launcher,"TryToStartEmulator",false,true));
            return new {ok=true};
        }
        if (action=="detect") {
            if (Pc || !(bool)Get(Connect,"AutoDetect") || (bool)Get(Connect,"AlwaysAutoDetect"))
                throw new Exception("请先固定 GUI 的 ADB 设备");
            var vm=Get(T("ViewModels.UI.SettingsViewModel"),"ConnectSettings");
            object[] error={""};
            if (!(bool)Call(vm,"DetectAdbConfig",error)!) throw new Exception(error[0].ToString());
            return new {ok=true};
        }
        if (action=="configure") {Configure(Patch(req.GetProperty("changes")));return new {ok=true};}
        if (action!="start") throw new Exception("未知请求");
        if (req.TryGetProperty("expected_profile",out var expectedProfile) &&
            (expectedProfile.GetString()!=ActiveProfile || req.GetProperty("client").GetString()!=Client ||
             req.GetProperty("address").GetString()!=(string)Get(Connect,"Address")))
            throw new Exception("配置、设备或客户端已改变，未提交任务");
        if (Hazards().Length!=0) throw new Exception("GUI 有脚本或结束后动作，需先排除冲突");
        var mode=req.GetProperty("mode").GetString()!;
        if (req.TryGetProperty("overrides",out var ov) &&
            ov.EnumerateObject().Any(p=>p.Name.EndsWith(".IsEnable",StringComparison.Ordinal) ||
                p.Name is "StartUp.AccountName" or "StartUp.AccountSwitchEnabled"))
            throw new Exception("临时参数不能直接修改勾选或切号设置");
        var edits=ov.ValueKind==JsonValueKind.Undefined ? [] : Patch(ov);
        object[] selected;
        if (mode=="switch" || mode=="task") {
            var kind=mode=="switch" ? "StartUp":req.GetProperty("task").GetString()!;
            if (!Fields.ContainsKey(kind)) throw new Exception("不支持该任务");
            var item=One(Current,kind);
            selected=[item];
            edits.Add(new Edit(item,Property(item,"IsEnable"),Optional(item,"IsEnable"),true));
            if (mode=="task" && kind=="StartUp")
                edits.Add(new Edit(item,Property(item,"AccountSwitchEnabled"),Optional(item,"AccountSwitchEnabled"),false));
            if (mode=="switch") {
                CheckSwitch();
                string n=req.GetProperty("account").GetString()!;
                if (string.IsNullOrWhiteSpace(n)) throw new Exception("缺少切换目标");
                edits.Add(new Edit(item,Property(item,"AccountName"),Get(item,"AccountName"),n));
                edits.Add(new Edit(item,Property(item,"AccountSwitchEnabled"),Optional(item,"AccountSwitchEnabled"),true));
            }
        } else if (mode is "daily" or "remaining") {
            selected=Items(Current).Where(x=>Enabled(x) && (mode=="daily" || Kind(x)!="StartUp")).ToArray();
            foreach(var wake in selected.Where(x=>Kind(x)=="StartUp"))
                edits.Add(new Edit(wake,Property(wake,"AccountSwitchEnabled"),Optional(wake,"AccountSwitchEnabled"),false));
        } else throw new Exception("不支持的模式");
        if (req.TryGetProperty("queue",out var queue)) {
            if (mode=="switch") throw new Exception("切号必须单独执行");
            var list=Items(Current);
            int previous=-1;
            var subset=new List<object>();
            foreach (var row in queue.EnumerateArray()) {
                int index=row.GetProperty("index").GetInt32();
                if (index<=previous || index>=list.Length || !selected.Contains(list[index]) ||
                    Kind(list[index])!=row.GetProperty("type").GetString())
                    throw new Exception("预览后队列发生变化，未提交任务");
                var item=list[index];
                var fields=Fields.GetValueOrDefault(Kind(item),[]).Append("IsEnable")
                    .ToDictionary(k=>k,k=>Optional(item,k));
                if (!JsonElement.DeepEquals(row.GetProperty("settings"),JsonSerializer.SerializeToElement(fields)))
                    throw new Exception("预览后任务参数已变化，未提交任务");
                previous=index;
                subset.Add(item);
            }
            selected=subset.ToArray();
        }
        if (selected.Length==0) throw new Exception("GUI 没有勾选可执行任务");
        runId=req.GetProperty("id").GetString()!;
        if (selected.Any(x=>Kind(x)=="Custom")) throw new Exception("自定义脚本任务请通过 GUI 手动执行");
        _=Run(mode,selected,edits);
        return new {ok=true,id=runId};
    }
}
