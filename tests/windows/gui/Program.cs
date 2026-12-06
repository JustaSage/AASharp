// Minimal stand-in for the public WPF API, for testing the actual .NET hook on a non-Windows worker.
using MaaWpfGui.Configuration.Single.MaaTask;
using MaaWpfGui.States;
using MaaWpfGui.Helper;
using MaaWpfGui.Configuration.Factory;
// The real WPF assembly is mapped before the application is ready.
Console.WriteLine(typeof(System.Windows.Application).Assembly.GetName().Name);
await Task.Delay(500);
System.Windows.Application.Initialize();
var window=System.Windows.Application.Current!.MainWindow;
if (args.Contains("--check-ordinary-labels")) {
    await Task.Delay(650);
    if (window.Title!="MAA mock" || window.Tray.Icon.Text!="MaaAssistantArknights")
        throw new Exception("Plain MAA was relabeled");
    return;
}
var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
System.Windows.Application.Current!.MainWindow.Closed += () => {
    var folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
    if (window.Title!="MAA mock updated (已注入)" || window.Tray.Icon.Text!="MaaAssistantArknights (已注入)")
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
 public class StartUpTask:BaseTask { public bool? AccountSwitchEnabled {get;set;}=true; public string AccountName {get;set;}="original"; }
 public class AwardTask:BaseTask { public bool Award {get;set;}=true; public bool Mail {get;set;} public bool SignInEvent {get;set;}
     public bool Orundum {get;set;} public bool Mining {get;set;} public bool FreeGacha {get;set;} }
}
namespace MaaWpfGui.Configuration.Factory {
 public class Config {
    public List<BaseTask> TaskQueue {get;}=[new StartUpTask(),new AwardTask()];
    public Config Gui=>this; public Config StartUpSettings=>this; public Config RuntimeSettings=>this; public Config ConnectSettings=>this;
    public string ClientType=>"Official";public string PreRunScript=>"";public string PostRunScript=>"";
    public string Address=>"127.0.0.1:12345";public string AdbPath=>"adb.exe";public string EmulatorPath=>"";
    public bool AlwaysAutoDetect=>false;public bool AutoDetect=>true;public bool RunDirectly {get;set;}
 }
 public class Root {
    public string Current=>"test";
    public Dictionary<string,Config> Configurations {get;}=new(){{"test",new Config()}};
 }
 public static class ConfigFactory {
    public static Root Root {get;}=new();
    public static Config CurrentConfig=>Root.Configurations[Root.Current];
    public static bool ConfigurationExists(string name)=>Root.Configurations.ContainsKey(name);
    public static bool AddConfiguration(string name,string copyFrom)=>Root.Configurations.TryAdd(name,new Config());
    public static bool DeleteConfiguration(string name)=>Root.Configurations.Remove(name);
 }
}
namespace MaaWpfGui.ViewModels.UI {
 public class SettingsViewModel { public static SettingsViewModel ConnectSettings {get;}=new(); public bool IsPCConnectConfig=>false; public bool AutoDetectConnection{get;set;}=true;
 public bool DetectAdbConfig(ref string error) {
    // MAA refreshes the title after the device or profile changes.
    System.Windows.Application.Current!.MainWindow.DataContext.WindowTitle="MAA mock updated";
    return true;
 } }
}
namespace MaaWpfGui.States {
 public class RunningState {
    public static RunningState Instance {get;}=new();
    public bool Idle {get;set;}=true;
    public bool CanInterrupt(){
        var folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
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
    public static QueueVM TaskQueueViewModel {get;}=new();public static Proxy AsstProxy {get;}=new();
 }
 public class Proxy {
    public event Action<int,object> AsstSubTaskMsgEvent;
    public void Switch(string target)=>AsstSubTaskMsgEvent?.Invoke(1,new {What="AccountSwitch",Details=new Dictionary<string,string>{{"account_name",target}}});
 }
 public class Row {public bool? IsEnable{get;set;}=true;public string StatusDisplay {get;set;}="Idle";}
 public class QueueVM {
    public void RefreshTaskModel(BaseTask task) {
        if (TaskItemViewModels[1].IsEnable!=task.IsEnable) throw new Exception("Stale checkbox");
    }
    public static bool IsTaskEnable(BaseTask task)=>task.IsEnable==true;
    public List<Row> TaskItemViewModels {get;}=[new(),new()];
    public List<object> LogItemViewModels {get;}=[];
    public object PostActionSetting=>new {Shutdown=false,Hibernate=false,Sleep=false,ExitArknights=false,ExitSelf=false,
        ExitEmulator=false,ExitPCClient=false,LockScreen=false,BackToAndroidHome=false};
    public async Task LinkStartWithTasks(IEnumerable<BaseTask> rows) {
        RunningState.Instance.Idle=false;
        foreach(var row in TaskItemViewModels)row.StatusDisplay="Skipped";
        await Task.Delay(20);
        foreach(var item in rows) {
            if (item is StartUpTask t && t.AccountSwitchEnabled==true) Instances.AsstProxy.Switch(t.AccountName=="mismatch"?"wrong":t.AccountName);
            TaskItemViewModels[ConfigFactory.CurrentConfig.TaskQueue.IndexOf(item)].StatusDisplay="Completed";
        }
        await Task.Delay(30);
        RunningState.Instance.Idle=true;
    }
    public Task StopManuallyAsync(){RunningState.Instance.Idle=true;return Task.CompletedTask;}
 }
}

namespace MaaWpfGui.Models {
 public class TaskSettingVisibilityInfo {public static BaseTask CurrentTask=>ConfigFactory.CurrentConfig.TaskQueue[1];}
}
