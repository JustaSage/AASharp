// Minimal stand-in for the public WPF API for isolated Windows integration tests.
using MaaWpfGui.Configuration.Single.MaaTask;
using MaaWpfGui.States;
using MaaWpfGui.Helper;
using MaaWpfGui.Configuration.Factory;
// The real WPF assembly is mapped before the application is ready.
Console.WriteLine(typeof(System.Windows.Application).Assembly.GetName().Name);
await Task.Delay(500);
if (args.Contains("--check-branded-labels"))
    System.Windows.Application.Initialize("夜班 - MAA (主号) - v6.23.3 (已注入)","MaaAssistantArknights (已注入)");
else
    System.Windows.Application.Initialize();
Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,"debug"));
File.Open(Path.Combine(AppContext.BaseDirectory,"debug","asst.log"),FileMode.OpenOrCreate,FileAccess.Write,FileShare.ReadWrite).Dispose();
var window=System.Windows.Application.Current!.MainWindow;
if (args.Contains("--check-guide")) {
    GuideChecks.Run(window.DataContext);
    return;
}
if (Connection.Mode("mock-profiles")) {
    while (!Connection.Mode("mock-profiles-end")) await Task.Delay(50);
    return;
}
if (args.Contains("--check-ordinary-labels")) {
    await Task.Delay(650);
    if (window.Title!="MAA mock" || window.Tray.Icon.Text!="MaaAssistantArknights")
        throw new Exception("Plain MAA was relabeled");
    return;
}
if (args.Contains("--check-branded-labels")) {
    async Task ExpectLabels(string title) {
        for (int i=0;i<100;i++) {
            if (window.Title==title && window.Tray.Icon.Text=="MaaAssistantArknights with AA#") return;
            await Task.Delay(20);
        }
        throw new Exception($"Unexpected labels: '{window.Title}', '{window.Tray.Icon.Text}'");
    }
    await ExpectLabels("MAA with AA# - 夜班 (主号) - v6.23.3");
    foreach (var (input,expected) in new[] {
        ("MAA","MAA with AA#"),
        ("MAA (小号) - v6.23.3 - MuMu (16384)","MAA with AA# (小号) - v6.23.3 - MuMu (16384)"),
        ("MAA with AA# - 已完成","MAA with AA# - 已完成"),
        ("自定义标题","MAA with AA# 自定义标题"),
    }) {
        window.DataContext.WindowTitle=input;
        await ExpectLabels(expected);
    }
    return;
}
var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
System.Windows.Application.Current!.MainWindow.Closed += () => {
    var folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
    if (window.Title!="MAA with AA# mock updated" || window.Tray.Icon.Text!="MaaAssistantArknights with AA#")
        throw new Exception("Bridge label is missing, duplicated or replaced the original text");
    string id=File.ReadAllText(Path.Combine(folder,"mock-expected-close"));
    using var ack=System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder,"response-"+id+".json")));
    if (ack.RootElement.GetProperty("id").GetString()!=id ||
        ack.RootElement.GetProperty("state").GetString()!="close_requested")
        throw new Exception("Window.Close ran without its acknowledgement");
    closed.SetResult();
};
await Task.WhenAny(closed.Task,Task.Delay(TimeSpan.FromMinutes(3)));
namespace MaaWpfGui.Configuration.Single.MaaTask {
 public class BaseTask { public bool? IsEnable {get;set;}=true; }
 public sealed class DepotMaintainTask : BaseTask {
    public bool UpdateDepot=>true;
    public bool IsStageManually=>false;
    public bool SkipDuringActivity=>false;
    public bool SkipDuringResourceCollection=>false;
    public bool OnlyFirstInsufficientPlan=>false;
    public bool SortByProgress=>false;
    public bool CountDualChipAsChipPack=>false;
    public bool UseAutoSeries=>true;
    public bool UseMedicine=>true;
    public bool UseStone=>true;
    public bool UseExpiringMedicine=>true;
    public object[] PlanList=>[new { Stage="1-7", DropId="test", DropCount=5, UseMedicine=false,
        MedicineCount=0, UseStone=true, StoneCount=1, OtherSetting="never-export-this" }];
 }
 public class StartUpTask:BaseTask { public bool? AccountSwitchEnabled {get;set;}=true; public string AccountName {get;set;}="original"; }
 public class AwardTask:BaseTask { public bool Award {get;set;}=true; public bool Mail {get;set;} public bool SignInEvent {get;set;}
     public bool Orundum {get;set;} public bool Mining {get;set;} public bool FreeGacha {get;set;} }
}
namespace MaaWpfGui.Configuration.Factory {
 public class MockMumu {
    public bool IsEnabled {get;set;}=!Connection.Mode("mock-cold-mumu");
    public string EmulatorPath {get;set;}="local-install";
    public bool EnableBridgeConnection=>Connection.Mode("mock-bridge-index");
    public int InstanceIndex=>2;
 }
 public class Connection {
    public static bool Mode(string name)=>File.Exists(Path.Combine(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!,name));
    public string Address {get;set;}="127.0.0.1:12345"; public string AdbPath {get;set;}="adb.exe";
    public List<string> AddressHistory {get;}=["127.0.0.1:12345"];
    private bool autoDetect=true;
    public bool AlwaysAutoDetect {get;set;}
    public bool AutoDetect {get=>autoDetect && !Mode("mock-fixed-adb");set=>autoDetect=value;}
    public bool KillAdbOnExit=>Mode("mock-kill-adb");
    string preset="MuMuEmulator12", touch="MiniTouch";
    public string Config {get=>Mode("mock-general")?"General":preset;set=>preset=value;}
    public string TouchMode {get=>touch;set {
        if (!Mode("mock-refuse-touch") || value!="MumuExtras") touch=value;
    }}
    public MockMumu Mumu12 {get;}=new();
    public object Extras=>Mode("mock-old-extra")?(object)new {}:
        new { Mumu12 };
 }
 public class Config {
    public List<BaseTask> TaskQueue {get;}=[new StartUpTask(),new AwardTask()];
    public Config() { if (Connection.Mode("mock-depot")) TaskQueue.Add(new DepotMaintainTask()); }
    public MockActions PostActions{get;set;}=MockActions.None;
    public Config Gui=>this; public Config StartUpSettings=>this; public Config RuntimeSettings=>this; public Connection ConnectSettings {get;}=new();
    public string ClientType {get;set;}="Official";public string PreRunScript=>"";public string PostRunScript=>"";
    public string Address=>"127.0.0.1:12345";public string AdbPath=>"adb.exe";public string EmulatorPath=>"";
    public bool AlwaysAutoDetect=>false;public bool AutoDetect=>true;public bool RunDirectly {get;set;}
 }
 public class Root {
    public object Timers {get;}=new {
        ForceScheduledStart=false, ScheduledWakeUp=false, CustomConfig=true,
        List=new object[]{
            new {IsEnabled=(bool?)true, Hour=0, Minute=1, Config="夜班 / B"},
            new {IsEnabled=(bool?)null, Hour=0, Minute=1, Config="test"},
            new {IsEnabled=false, Hour=8, Minute=59, Config="test"}
        }
    };
    public TestGuideConfig Gui {get;}=new();
    public string Current{get;set;}="test";
    public Dictionary<string,Config> Configurations {get;}=new(){{"test",new Config()}};
    public Root() {
        if (!Connection.Mode("mock-profiles")) return;
        Configurations["夜班 / B"]=new Config{PostActions=Connection.Mode("mock-host") ? MockActions.None : MockActions.ExitSelf};
        ((StartUpTask)Configurations["夜班 / B"].TaskQueue[0]).AccountName="alternate";
        string file=Path.Combine(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!,"mock-selected-profile");
        if (File.Exists(file)) Current=File.ReadAllText(file);
    }
 }
 public static class ConfigFactory {
    public static Root Root {get;}=new();
    public static List<string> ConfigKeys=>Root.Configurations.Keys.ToList();
    public static bool SwitchConfig(string name) {
        if (!ConfigurationExists(name)) return false;
        Root.Current=name;
        return true;
    }
    public static Config CurrentConfig=>Root.Configurations[Root.Current];
    public static bool ConfigurationExists(string name)=>Root.Configurations.ContainsKey(name);
    public static bool AddConfiguration(string name,string copyFrom)=>Root.Configurations.TryAdd(name,new Config());
    public static bool DeleteConfiguration(string name)=>Root.Configurations.Remove(name);
 }
}
namespace MaaWpfGui.Models.EmulatorConnectionExtra {
 public class MuMu12Extra {
    static MockMumu Model=>ConfigFactory.CurrentConfig.ConnectSettings.Mumu12;
    public bool EnableBridgeConnection=>Connection.Mode("mock-vm-bridge-index");
    public bool Enable {get;set {
        if (value) throw new Exception("Unexpected modal: Connection.MuMu.ExtrasEnabled.Tip");
        field=value;
        Model.IsEnabled=value;
        NotifyOfPropertyChange(nameof(Enable));
        ViewModels.UI.SettingsViewModel.ConnectSettings.OnMuMuExtrasEnableChanged(value);
    }}=Model.IsEnabled;
    protected void NotifyOfPropertyChange(string name) {
        if (name!=nameof(Enable) || Enable!=Model.IsEnabled) throw new Exception("Invalid notification");
        File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!,"mock-notified"),Enable.ToString());
    }
    public string EmulatorPath {get=>Model.EmulatorPath;set=>Model.EmulatorPath=value;}
 }
}
namespace MaaWpfGui.ViewModels.UI {
 public class SettingsViewModel { public static SettingsViewModel ConnectSettings {get;}=new(); public bool IsPCConnectConfig=>false;
 static Connection Model=>ConfigFactory.CurrentConfig.ConnectSettings;
 public bool AutoDetectConnection {get=>Model.AutoDetect;set=>Model.AutoDetect=value;}
 public bool AlwaysAutoDetectConnection {get=>Model.AlwaysAutoDetect;set=>Model.AlwaysAutoDetect=value;}
 public string ConnectConfig {get=>Model.Config;set=>Model.Config=value;}
 public string AdbPath {get=>Model.AdbPath;set=>Model.AdbPath=value;}
 public string TouchMode {get=>Model.TouchMode;set=>Model.TouchMode=value;}
 public string ConnectAddress {
    get=>Connection.Mode("mock-stale-address")?"127.0.0.1:1":Model.Address;
    set { Model.Address=value; Model.AddressHistory.Add(value); }
 }
 public bool KillAdbOnExit=>Connection.Mode("mock-vm-kill-adb");
 public void OnMuMuExtrasEnableChanged(bool enabled) {
    File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!,"mock-touch-option"),enabled.ToString());
 }
 public Models.EmulatorConnectionExtra.MuMu12Extra ExtraConfig {get;}=new();
 public string ScreencapMethod {get;set;}="MumuExtras";
 public object TestLinkImage {get;set;}=new { PixelWidth=1280, PixelHeight=720 };
 public async Task TestLinkAndGetImage() {
    File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!,"mock-tested-capture"),"");
    await Task.Delay(20);
    if (!Connection.Mode("mock-no-frame")) TestLinkImage=new { PixelWidth=1280, PixelHeight=720 };
    if (!Connection.Mode("mock-no-method")) ScreencapMethod=Connection.Mode("mock-fallback")?"RawByNc":"MumuExtras";
 }
 public bool DetectAdbConfig(ref string error) {
    // MAA refreshes the title after the device or profile changes.
    System.Windows.Application.Current!.MainWindow.DataContext.WindowTitle="MAA mock updated";
    return true;
 } }
}
namespace MaaWpfGui.States {
 public class RunningState {
    public static RunningState Instance {get;}=new();
    public record Sample(bool Idle,string Owner,bool Stopping=false);
    public sealed class Change(Sample before,Sample after) : EventArgs {
       public Sample OldState {get;}=before;
       public Sample NewState {get;}=after;
    }
    public event EventHandler<Change> StateChanged;
    Sample snapshot=new(true,"None");
    public bool Idle {get=>snapshot.Idle;set=>Move(value,value?"None":"TaskQueue");}
    void Move(bool idle,string owner,bool stopping=false){
        var old=snapshot;
        snapshot=new(idle,owner,stopping);
        StateChanged?.Invoke(this,new Change(old,snapshot));
    }
    public void SetIdle(bool value,string caller)=>Move(value,"None");
    public void RequestStop()=>Move(false,"TaskQueue",true);
    public bool CanInterrupt(){
        var folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
        foreach (string mode in new[]{"other","completed","skipped","failed","stopped","active","finish"}) {
            var flag=Path.Combine(folder,"mock-time-"+mode);
            if (!File.Exists(flag)) continue;
            File.Delete(flag);
            Instances.TaskQueueViewModel.SimulateStart(mode);
        }
        // Finish an entire native queue before the next status snapshot.
        foreach (var marker in new[]{"mock-native-cycle","mock-connection-cycle"}) {
           string path=Path.Combine(folder,marker);
           if (!File.Exists(path)) continue;
           File.Delete(path);
           Move(false,marker=="mock-native-cycle"?"TaskQueue":"None");
           Move(true,"None");
        }
        if (File.Exists(Path.Combine(folder,"mock-busy"))) return false;
        var control=Path.Combine(folder,"mock-busy-after-ack");
        if (File.Exists(control) && File.Exists(Path.Combine(folder,"response-"+File.ReadAllText(control)+".json"))) {
            File.WriteAllText(Path.Combine(folder,"mock-rechecked"),"");
            return false;
        }
        return Idle;
    }
 }
}
namespace MaaWpfGui.Helper {
 public static class Instances {
    public static TestGuideSettings SettingsViewModel {get;}=new();
    public static QueueVM TaskQueueViewModel {get;}=new();public static Proxy AsstProxy {get;}=new();
 }
 public class Proxy {
    bool connected;
    bool invalidated;
    bool coreTail;
    public void CompleteCallbacks() => coreTail=Connection.Mode("mock-hold-core-tail");
    public bool AsstRunning() {
        if (!RunningState.Instance.Idle) return true;
        if (!coreTail || !Connection.Mode("mock-hold-core-tail")) return false;
        // The native queue is still draining after the GUI received AllTasksCompleted.
        string folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
        File.WriteAllText(Path.Combine(folder,"mock-core-polled-after-idle"),"");
        return true;
    }
    public bool Connected {
        get=>!invalidated && !Connection.Mode("mock-general") && (connected || !Connection.Mode("mock-disconnected"));
        set { invalidated=!value; connected=value; }
    }
    readonly string _connectedAddress="127.0.0.1:12345";
    readonly string _connectedAdb="adb.exe";
    private nint GetHandle()=>Connected && _connectedAdb.Length!=0 && _connectedAddress.Length!=0 ? (nint)7 : 0;
    public bool AsstConnect(ref string error) {
        if (RunningState.Instance.Idle) throw new Exception("GUI wasn't reserved during connect");
        connected=!Connection.Mode("mock-fail-connect");
        return connected;
    }
    public event Action<int,object> AsstSubTaskMsgEvent;
    public void Switch(string target)=>AsstSubTaskMsgEvent?.Invoke(1,new {What="AccountSwitch",Details=new Dictionary<string,string>{{"account_name",target}}});
 }
 public class Row {public bool? IsEnable{get;set;}=true;public string StatusDisplay {get;set;}="Idle";}
 public class QueueVM {
    // A previous-day tick exercises the optional native clock field without
    // making our fixed 00:01 timer sensitive to the time of this test.
    private readonly DateTime _lastTimerElapsed=DateTime.Today.AddDays(-1);
    public void RefreshTaskModel(BaseTask task) {
        if (TaskItemViewModels[1].IsEnable!=task.IsEnable) throw new Exception("Stale checkbox");
    }
    public static bool IsTaskEnable(BaseTask task)=>task.IsEnable==true;
    public List<Row> TaskItemViewModels {get;}=ConfigFactory.CurrentConfig.TaskQueue.Select(_=>new Row()).ToList();
    public List<object> LogItemViewModels {get;}=[];
    public object PostActionSetting=>new {Shutdown=false,Hibernate=false,Sleep=false,ExitArknights=false,ExitSelf=false,
        ExitEmulator=false,ExitPCClient=false,LockScreen=false,BackToAndroidHome=false};
    string testMode;
    public void SimulateStart(string mode) {
        if(mode=="finish"){RunningState.Instance.Idle=true;return;}
        testMode=mode;
        try {
            if(mode=="other") LinkStart().GetAwaiter().GetResult();
            else HandleScheduledStart(0).GetAwaiter().GetResult();
        } finally {testMode=null;}
    }
    private async Task HandleScheduledStart(int index) => await LinkStart();
    public async Task LinkStart() => await LinkStartWithTasks(ConfigFactory.CurrentConfig.TaskQueue);
    public async Task LinkStartWithTasks(IEnumerable<BaseTask> rows) {
        if(testMode!=null) {
            foreach(var row in TaskItemViewModels) row.StatusDisplay="Idle";
            RunningState.Instance.Idle=false;
            foreach(var row in TaskItemViewModels) row.StatusDisplay="Completed";
            if(testMode=="failed") TaskItemViewModels[0].StatusDisplay="Error";
            if(testMode=="skipped") TaskItemViewModels[0].StatusDisplay="Skipped";
            if(testMode=="stopped") RunningState.Instance.RequestStop();
            if(testMode!="active") RunningState.Instance.Idle=true;
            return;
        }
        RunningState.Instance.Idle=false;
        foreach(var row in TaskItemViewModels)row.StatusDisplay="Skipped";
        if (Connection.Mode("mock-host")) await HostedQueue.Record(rows);
        await Task.Delay(20);
        foreach(var item in rows) {
            if (item is StartUpTask t && t.AccountSwitchEnabled==true) Instances.AsstProxy.Switch(t.AccountName=="mismatch"?"wrong":t.AccountName);
            TaskItemViewModels[ConfigFactory.CurrentConfig.TaskQueue.IndexOf(item)].StatusDisplay="Completed";
        }
        await Task.Delay(30);
        Instances.AsstProxy.CompleteCallbacks();
        RunningState.Instance.Idle=true;
    }
    public Task StopManuallyAsync(){RunningState.Instance.Idle=true;return Task.CompletedTask;}
 }
}

namespace MaaWpfGui.Services {
 public static class MaaService {
    static int next;
    static string log=>Path.Combine(AppContext.BaseDirectory,"debug","asst.log");
    static void Receipt(int id,int pid,bool ok) {
        var json=System.Text.Json.JsonSerializer.Serialize(new {async_call_id=id,what="Screencap",details=new {ret=ok}});
        File.AppendAllText(log,$"[2026-12-07 00:00:00.000][INF][Px{pid}][Tx1] Assistant::append_callback | AsyncCallInfo {json}\n");
    }
    internal static int AsstAsyncScreencap(nint handle,bool block) {
        if (handle!=7 || block) throw new Exception("Wrong GUI handle or blocking capture");
        int id=++next;
        Receipt(id,Environment.ProcessId+1,true);
        Receipt(id+1,Environment.ProcessId,true);
        _=Task.Run(async ()=>{
            await Task.Delay(50);
            Receipt(id,Environment.ProcessId,!Connection.Mode("mock-fail-frame"));
        });
        return id;
    }
    internal static unsafe ulong AsstGetImage(nint handle,byte* dest,ulong size) {
        if (Connection.Mode("mock-fail-frame")) throw new Exception("Read stale cache after capture failure");
        byte[] png=Convert.FromBase64String(next%2==1
            ? "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGMQY2RiZmEFAACuACaO4k0UAAAAAElFTkSuQmCC"
            : "iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGNQZGRiZmEFAADwADFyS2kaAAAAAElFTkSuQmCC");
        if (Connection.Mode("mock-bad-frame")) return ulong.MaxValue;
        png.CopyTo(new Span<byte>(dest,(int)size));
        return (ulong)png.Length;
    }
 }
}

namespace MaaWpfGui.Models {
 public class TaskSettingVisibilityInfo {public static BaseTask CurrentTask=>ConfigFactory.CurrentConfig.TaskQueue[1];}
}
