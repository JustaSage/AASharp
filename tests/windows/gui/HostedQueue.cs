// SPDX-License-Identifier: CC0-1.0
using System.Text.Json;
using MaaWpfGui.Configuration.Factory;
using MaaWpfGui.Configuration.Single.MaaTask;

namespace MaaWpfGui.Helper;

// Only the mock GUI emits these markers. The test can close the transport
// before allowing its first task to finish and count starts across restarts.
internal static class HostedQueue
{
    public static async Task Record(IEnumerable<BaseTask> rows)
    {
        string folder=Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")!;
        var entry=new {
            pid=Environment.ProcessId, profile=ConfigFactory.Root.Current,
            tasks=rows.Select(t=>t.GetType().Name).ToArray()
        };
        File.AppendAllText(Path.Combine(folder,"mock-runs.jsonl"),JsonSerializer.Serialize(entry)+"\n");
        for (int i=0; Connection.Mode("mock-hold-queue"); i++)
        {
            if (i>=1200) throw new TimeoutException("Mock queue was never released");
            await Task.Delay(50);
        }
        foreach (var row in rows.OfType<StartUpTask>())
            if (row.AccountSwitchEnabled==true) RecordSwitch(row.AccountName);
    }

    static void RecordSwitch(string account)
    {
        string prefix=$"[2026-01-01 00:00:00.000][INF][Px{Environment.ProcessId}][Tx1] ";
        var lines=new List<string> {
            prefix+"asst::Assistant::append_task StartUp "+JsonSerializer.Serialize(new {
                account_name=account,client_type="Official"
            })
        };
        void Emit(string name,string subtask="",string what="",object details=null) =>
            lines.Add(prefix+"Assistant::append_callback | "+name+" "+JsonSerializer.Serialize(new {
                taskchain="StartUp",taskid=7,subtask,what,details
            }));
        Emit("TaskChainStart");
        Emit("SubTaskStart","AccountSwitchTask");
        Emit("SubTaskExtraInfo","AccountSwitchTask","AccountSwitch",new {account_name=account});
        Emit("SubTaskCompleted","AccountSwitchTask");
        Emit("SubTaskCompleted","ProcessTask",details:new {task="Home"});
        Emit("TaskChainCompleted");
        File.AppendAllLines(Path.Combine(AppContext.BaseDirectory,"debug","asst.log"),lines);
    }
}
