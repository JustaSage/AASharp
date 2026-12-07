namespace AASharp;

internal static partial class Cli
{
    // Read complete UTF-8 lines appended since the first observation. Keep no
    // open handle across polls so the upstream logger can replace its file.
    sealed class ProgressTail
    {
        const int MaxLine = 256 * 1024;
        string? identity, anchor;
        long position;
        bool first = true, drop;
        readonly MemoryStream partial = new();

        public IEnumerable<(string FileId, long Offset, string Line)> Read(string path)
        {
            using var reader = ReadCurrent(path).GetEnumerator();
            while (true)
            {
                bool next;
                try { next = reader.MoveNext(); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
                {
                    first = false; // Newly created files will contain only new data.
                    yield break;
                }
                catch (Exception e) when (DiagnosticReadError(e)) { yield break; }
                if (!next) yield break;
                yield return reader.Current;
            }
        }

        IEnumerable<(string FileId, long Offset, string Line)> ReadCurrent(string path)
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) yield break;
            using var stream = OpenDiagnosticLog(path);
            var id = LogFileId(stream);
            if (identity != null && id != identity && Path.GetFileName(path) == "asst.log")
            {
                var backup = Path.Combine(Path.GetDirectoryName(path)!, "asst.bak.log");
                using var previous = OpenBackup(backup);
                if (previous != null)
                    foreach (var line in Drain(previous, identity)) yield return line;
            }
            foreach (var line in Drain(stream, id)) yield return line;
        }

        FileStream? OpenBackup(string path)
        {
            FileStream? stream = null;
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return null;
                stream = OpenDiagnosticLog(path);
                if (LogFileId(stream) == identity) return stream;
            }
            catch (Exception e) when (DiagnosticReadError(e)) { }
            stream?.Dispose();
            return null;
        }

        IEnumerable<(string FileId, long Offset, string Line)> Drain(FileStream stream, string id)
        {
            long end = stream.Length;
            if (first || id != identity || end < position ||
                (anchor != null && LogAnchor(stream, position, 64) != anchor))
            {
                identity = id;
                position = first ? end : 0;
                partial.SetLength(0);
                drop = false;
                if (position > 0)
                {
                    stream.Position = position - 1;
                    drop = stream.ReadByte() != '\n';
                }
                anchor = null;
            }
            stream.Position = position;
            first = false;
            var buffer = new byte[16384];
            while (position < end)
            {
                int n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, end - position));
                if (n == 0) break;
                int at = 0;
                while (at < n)
                {
                    int lf = Array.IndexOf(buffer, (byte)'\n', at, n - at);
                    int length = (lf < 0 ? n : lf + 1) - at;
                    if (partial.Length + length > MaxLine) drop = true;
                    if (!drop) partial.Write(buffer, at, length);
                    position += length;
                    at += length;
                    if (lf < 0) break;
                    if (!drop)
                    {
                        int count = (int)partial.Length;
                        string text = Encoding.UTF8.GetString(partial.GetBuffer(), 0, count).TrimEnd('\r', '\n');
                        partial.SetLength(0);
                        yield return (id, position - count, text);
                    }
                    partial.SetLength(0);
                    drop = false;
                }
            }
            anchor = LogAnchor(stream, position, 64);
        }
    }

    static readonly HashSet<string> ObservedTasks = new(("StartUp CloseDown Fight Mall Recruit Infrast Award Roguelike " +
        "UserDataUpdate Copilot SSSCopilot ParadoxCopilot Depot OperBox Reclamation Custom SingleStep VideoRecognition Debug").Split(' '));
    static readonly HashSet<string> RogueNodes = new(("StartExplore NextLevel StageTraderEnter StageSafeHouseEnter StageEncounterEnter " +
        "StageCombatOpsEnter StageEmergencyOps StageDreadfulFoe MissionCompletedFlag MissionFailedFlag StageTraderInvestSystemFull ExitThenAbandon").Split(' '));
    static readonly HashSet<string> OtherNodes = new(("StartButton2 MedicineConfirm StoneConfirm RecruitConfirm RecruitNowConfirm " +
        "InfrastDormDoubleConfirmButton").Split(' '));
    static readonly Regex ProgressCallback = new(
        @"^(?:\[[^\[\]\r\n]{1,90}\]\s*){0,12}Assistant::append_callback\s*\|\s*" +
        @"(TaskChainStart|TaskChainError|TaskChainCompleted|TaskChainStopped|SubTaskCompleted|SubTaskExtraInfo)\s+(\{.*\})\s*$",
        RegexOptions.CultureInvariant);
    static string ObservedTask(string? task) => task != null && ObservedTasks.Contains(task) ? task : "Unknown";

    static string? Milestone(string kind, string task, Obj data)
    {
        var detail = data["details"] as Obj ?? new();
        if (kind == "SubTaskCompleted" && Str(data, "subtask") == "ProcessTask")
        {
            var node = Str(detail, "task").Split('@')[^1].Split('-')[0];
            if ((task == "Roguelike" ? RogueNodes : OtherNodes).Contains(node)) return node;
        }
        if (kind != "SubTaskExtraInfo") return null;
        string what = Str(data, "what");
        switch (task, what)
        {
            case ("Roguelike", "StageInfo"):
                var name = Str(detail, "name");
                return name.Length is > 0 and <= 256 ? DiagnosticHash("stage:" + name) : null;
            case ("Roguelike", "RoguelikeCombatEnd"): return "battle-end";
            case ("Infrast", "EnterFacility"):
                if (detail["facility"] is JsonValue facility && facility.TryGetValue<string>(out var value) && value.Length <= 60 &&
                    detail["index"] is JsonValue index && index.TryGetValue<int>(out int n)) return DiagnosticHash($"{what}:{value}:{n}");
                break;
            case ("Fight", "StageDrops"):
                var stats = (detail["stats"] as Arr ?? []).Take(128).OfType<Obj>()
                    .Where(s => s["itemId"] is JsonValue id && id.TryGetValue<string>(out var key) && key.Length <= 64 &&
                                s["quantity"] is JsonValue qty && qty.TryGetValue<int>(out _))
                    .Select(s => (Str(s, "itemId"), Int(s, "quantity"))).OrderBy(pair => pair.Item1, StringComparer.Ordinal).ThenBy(pair => pair.Item2);
                return DiagnosticHash($"{what}:{Int(detail, "cur_times")}:{string.Join('|', stats)}");
            case ("Recruit", "RecruitResult" or "RecruitTagsSelected"): return $"{what}:{Int(detail, "slot")}";
        }
        return null;
    }

    sealed class ProgressTracker
    {
        readonly int stallAfter;
        ProgressTail tail = new();
        int pid, cycle;
        string task = "Unknown", receipt = "", runState = "", anchor = "";
        string? signal, chain, stall;
        double last;
        bool terminal, busy;
        Dictionary<(int, string), string> rows = new();
        readonly Queue<string> sent = new(), changes = new();
        readonly Dictionary<string, (double Time, string Origin)> failures = new();

        public ProgressTracker()
        {
            stallAfter = int.TryParse(Environment.GetEnvironmentVariable("MAA_STALL_SECONDS"), out var threshold)
                ? Math.Clamp(threshold, 30, 21600) : 600;
        }

        void Reset(int target, double now)
        {
            pid = target;
            cycle = 0;
            task = "Unknown";
            receipt = runState = anchor = "";
            signal = chain = stall = null;
            last = now;
            terminal = busy = false;
            tail = new();
            rows.Clear();
            sent.Clear();
            changes.Clear();
            failures.Clear();
        }

        static bool Fresh(Queue<string> recent, string key)
        {
            if (recent.Contains(key)) return false;
            if (recent.Count >= 256) recent.Dequeue();
            recent.Enqueue(key);
            return true;
        }

        void Emit(List<Alert> events, string kind, string name, string source, string? rid = null, long? idle = null)
        {
            var key = DiagnosticHash($"windows:{pid}:{kind}:{source}");
            if (Fresh(sent, key)) events.Add(new Alert(kind, name, key, rid, IdleSeconds: idle));
        }

        void Advance(List<Alert> events, double now, string name, string source)
        {
            if (stall != null) Emit(events, "progress_resumed", task, stall, idle: (long)(now - last));
            last = now;
            anchor = DiagnosticHash(source);
            stall = null;
            task = name;
            terminal = false;
        }

        void Failure(List<Alert> events, double now, string name, string origin, string key, string? rid = null)
        {
            bool hasRecent = failures.TryGetValue(name, out var previous) && now - previous.Time <= 30;
            if (!hasRecent || origin == "core" || previous.Origin != "core") failures[name] = (now, origin);
            if (!hasRecent || previous.Origin == origin) Emit(events, "task_failed", name, key, rid);
            stall = null;
            terminal = true;
        }

        static string RowStatus(Obj row) => Str(row, "status").ToLowerInvariant() switch {
            "inprogress" or "running" => "running", "completed" or "success" => "done",
            "error" or "failure" => "failed", _ => ""
        };

        public List<Alert> Observe(Obj snapshot, double now)
        {
            var events = new List<Alert>();
            int target = Int(snapshot, "pid");
            if (target <= 0 || Str(snapshot, "platform") != "windows" ||
                snapshot["idle"] is not JsonValue idle || !idle.TryGetValue<bool>(out bool isIdle)) return events;
            bool first = pid != target;
            if (first) Reset(target, now);
            var failed = new HashSet<string>();
            var advanced = new HashSet<string>();
            var current = new Dictionary<(int Index, string Task), string>();
            var tasks = snapshot["tasks"] as Arr ?? [];
            for (int i = 0; i < tasks.Count; i++)
                if (tasks[i] is Obj row) current[(i, ObservedTask(Str(row, "type")))] = RowStatus(row);
            var run = snapshot["run"] as Obj ?? new();
            string rid = AlertId(Str(run, "id")) ? Str(run, "id") : "";
            string state = Str(run, "state");
            bool freshFailure = !first && rid != "" && state == "failed" && (rid, state) != (receipt, runState);
            string running = current.FirstOrDefault(p => p.Value == "running").Key.Task ?? "Unknown";
            var runTasks = (run["tasks"] as Arr ?? []).Select(k => ObservedTask(k?.ToString())).ToList();
            if (!isIdle && (!busy || (state == "running" && rid != "" && rid != receipt)))
            {
                cycle++;
                chain = signal = stall = null;
                if (running == "Unknown" && state == "running" && runTasks.Count == 1) running = runTasks[0];
                string episode = state == "running" && rid != "" ? "receipt:" + rid : "manual:" + cycle;
                last = now;
                task = running;
                anchor = $"gui:{episode}:{running}";
                terminal = false;
            }
            if (DiagnosticFolder(snapshot) is string folder)
            foreach (var (file, offset, line) in tail.Read(Path.Combine(folder, "asst.log")))
            {
                if (!line.Contains("Assistant::append_callback", StringComparison.Ordinal)) continue;
                var match = ProgressCallback.Match(line);
                if (!match.Success) continue;
                try
                {
                    if (JsonNode.Parse(match.Groups[2].Value, documentOptions: new() { AllowDuplicateProperties = false }) is not Obj data) continue;
                    string kind = match.Groups[1].Value;
                    string name = ObservedTask(Str(data, "taskchain"));
                    int taskId = Math.Max(0, Int(data, "taskid"));
                    string currentChain = $"{name}:{taskId}";
                    string key = $"log:{file}:{offset}:{currentChain}";
                    if (kind.StartsWith("TaskChain", StringComparison.Ordinal) && taskId > 0 && !Fresh(changes, $"{kind}:{currentChain}")) continue;
                    switch (kind)
                    {
                        case "TaskChainError":
                            Failure(events, now, name, "core", taskId > 0 ? "chain:" + currentChain : key);
                            failed.Add(name);
                            chain = signal = null;
                            break;
                        case "TaskChainStopped":
                            chain = signal = stall = null;
                            terminal = true;
                            break;
                        case "TaskChainStart":
                            if (chain == currentChain) break;
                            Advance(events, now, name, key);
                            advanced.Add(name);
                            chain = currentChain;
                            signal = null;
                            break;
                        case "TaskChainCompleted":
                            Advance(events, now, name, key);
                            advanced.Add(name);
                            chain = signal = null;
                            break;
                        default:
                            string? next = Milestone(kind, name, data);
                            if (next == null || (chain == currentChain && signal == next)) break;
                            Advance(events, now, name, key);
                            advanced.Add(name);
                            chain = currentChain;
                            signal = next;
                            break;
                    }
                }
                catch (JsonException) { }
            }
            var errored = current.Where(p => !first && p.Value == "failed" && rows.GetValueOrDefault(p.Key) != p.Value)
                .Select(p => p.Key.Task).ToList();
            if (freshFailure)
            {
                var evidence = (run["evidence"] as Arr ?? []).Select(e => e?.ToString() ?? "")
                    .FirstOrDefault(v => v.EndsWith(":Error", StringComparison.Ordinal) || v.EndsWith(":failure", StringComparison.Ordinal));
                var previous = rid == receipt && runState == "running" ? task : "Unknown";
                string name = evidence != null ? ObservedTask(evidence.Split(':')[0]) :
                    runTasks.Count == 1 ? runTasks[0] : errored.FirstOrDefault() ?? previous;
                if (failed.Count == 0)
                {
                    Failure(events, now, name, "receipt", "receipt:" + rid, rid);
                    failed.Add(name);
                }
                else if (failed.Contains(name) && name != "Unknown" && (evidence != null || runTasks.Count == 1))
                {
                    var matches = events.Where(e => e.Kind == "task_failed" && e.Task == name).ToArray();
                    if (matches.Length == 1)
                        events[events.IndexOf(matches[0])] = matches[0] with { Receipt = rid };
                }
            }
            foreach (var name in errored)
                if (failed.Add(name)) Failure(events, now, name, "row", $"row-error:{name}:{anchor}");
            foreach (var (row, status) in current.OrderBy(p => p.Value == "running"))
                if (!first && (!isIdle || busy) && status is "running" or "done" && rows.GetValueOrDefault(row) != status &&
                    failed.Count == 0 && !advanced.Contains(row.Task) && chain?.StartsWith(row.Task + ":", StringComparison.Ordinal) != true)
                    Advance(events, now, row.Task, $"row:{row}:{status}:{anchor}");
            if (isIdle) chain = signal = stall = null;
            else if (stall == null && !terminal && now - last >= stallAfter)
            {
                stall = anchor;
                Emit(events, "stalled", task, stall, idle: (long)(now - last));
            }
            busy = !isIdle;
            rows = current;
            receipt = rid;
            runState = state;
            return events;
        }
    }
}
