namespace AASharp;

internal static partial class Cli
{
    // An active workflow reuses the GUI replies it already owns. A persistent
    // observer can call Tick instead. There is one observer per mailbox.
    sealed class AlertMonitor : IDisposable
    {
        readonly ProgressTracker tracker = new();
        readonly Queue<Alert> pending = new();
        readonly Stopwatch clock = Stopwatch.StartNew();
        FileStream? lease;
        (int Pid, string? Receipt, string? Workflow)? busy;
        string? lastTerminal;
        double? disconnected;
        double nextPoll;
        bool reported;

        public void Dispose()
        {
            lease?.Dispose();
            lease = null;
        }

        bool Leader()
        {
            if (lease != null) return true;
            var file = new FileStream(Path.Combine(Dir, "monitor.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
            try
            {
                file.Lock(0, 1);
                lease = file;
                return true;
            }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { return false; }
            finally { if (lease == null) file.Dispose(); }
        }

        void Flush()
        {
            while (pending.TryPeek(out var next))
            {
                PublishAlert(next);
                pending.Dequeue();
            }
        }

        public void Observe(Obj snapshot, Obj job)
        {
            if (!Leader()) return;
            Flush();
            disconnected = null;
            reported = false;
            var run = snapshot["run"] as Obj;
            int pid = Int(snapshot, "pid");
            bool same = job["target"] is Arr { Count: >= 2 } target &&
                target[0]?.ToString() == Str(snapshot, "platform") && target[1]?.ToString() == pid.ToString(CultureInfo.InvariantCulture);
            string runId = Str(run, "id");
            string? receipt = Str(run, "state") is "running" or "pending" or "starting" && AlertId(runId) ? runId : null;
            string jobReceipt = Str(job, "receipt");
            string workflow = Str(job, "id");
            var previous = busy;
            busy = Flag(snapshot, "idle", true) ? null :
                (pid, receipt, same && receipt == jobReceipt ? workflow : null);
            foreach (var original in tracker.Observe(snapshot, clock.Elapsed.TotalSeconds))
            {
                var item = original;
                if (item.Receipt == null && same && AlertId(jobReceipt) && jobReceipt == runId &&
                    (receipt != null || previous is { } earlier && earlier.Pid == pid && earlier.Receipt == runId))
                    item = item with { Receipt = jobReceipt };
                if (same && item.Receipt != null && item.Receipt == jobReceipt)
                    item = item with {
                        Workflow = workflow,
                        Task = item.Task == "Unknown" ? Str(job["request"], "task", "Unknown") : item.Task
                    };
                if (item.Kind == "task_failed" && item.Receipt != null)
                    item = item with { Key = $"receipt-failure:{item.Receipt}:{item.Workflow}:{item.Task}" };
                pending.Enqueue(item);
            }
            Flush();
        }

        public void Tick()
        {
            var job = Current();
            if (Str(job, "state") is "failed" or "needs_attention" && lastTerminal != Str(job, "id"))
            {
                TerminalEvent(job);
                lastTerminal = Str(job, "id");
            }
            double now = clock.Elapsed.TotalSeconds;
            if (now < nextPoll || !Directory.Exists(Dir) || (lease == null && !File.Exists(Path.Combine(Dir, "windows.lock")))) return;
            nextPoll = now + 2;
            if (!Leader()) return;
            Flush();
            Obj snapshot;
            try { snapshot = VerifiedApp(Rpc("status", timeout: 1.5), AppPath()); }
            catch (Exception e) when (DiagnosticReadError(e) || e is TimeoutException)
            {
                disconnected ??= now;
                if (busy is { } active && !reported && now - disconnected.Value >= 15)
                {
                    PublishAlert(new Alert("bridge_unreachable", "Unknown", $"lost:{active.Pid}:{active.Receipt}:{disconnected}",
                        active.Receipt, active.Workflow, Code: "bridge"));
                    reported = true;
                }
                if (busy == null) nextPoll = now + 10;
                return;
            }
            Observe(snapshot, job);
        }
    }
}
