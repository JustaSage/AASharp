using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    // Use Windows' system SQLite and the original alerts.sqlite3 schema so CLI
    // and existing MCP clients can share a cursor without starting a database.
    sealed class AlertDb : IDisposable
    {
        const string Library = "winsqlite3.dll";
        nint db;
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint db, int flags, nint vfs);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_busy_timeout(nint db, int millis);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_close_v2(nint db);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint stmt, nint tail);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_text(nint stmt, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int count, nint destroy);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_blob(nint stmt, int index, byte[] bytes, int count, nint destroy);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_int64(nint stmt, int index, long value);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_bind_double(nint stmt, int index, double value);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_step(nint stmt);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_finalize(nint stmt);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern long sqlite3_column_int64(nint stmt, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern double sqlite3_column_double(nint stmt, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern nint sqlite3_column_text(nint stmt, int index);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int sqlite3_column_type(nint stmt, int index);

        static void Check(int code)
        {
            if (code != 0) throw new IOException($"无法访问本地告警数据库，SQLite 错误 {code}");
        }

        public AlertDb(bool write)
        {
            if (write) Directory.CreateDirectory(Dir);
            try
            {
                Check(sqlite3_open_v2(AlertPath, out db, write ? 6 : 1, 0)); // READWRITE|CREATE or READONLY
                Check(sqlite3_busy_timeout(db, 3000));
                Exec(write ? "BEGIN IMMEDIATE" : "BEGIN");
            }
            catch { Dispose(); throw; }
        }

        public void Dispose()
        {
            if (db != 0) sqlite3_close_v2(db);
            db = 0;
        }

        public sealed class Row : IDisposable
        {
            nint stmt;
            public Row(nint db, string sql, object?[] values)
            {
                try
                {
                    Check(sqlite3_prepare_v2(db, sql, -1, out stmt, 0));
                    for (int i = 0; i < values.Length; i++)
                        Check(values[i] switch {
                            null => 0, // unbound parameters are NULL
                            long n => sqlite3_bind_int64(stmt, i+1, n),
                            double d => sqlite3_bind_double(stmt, i+1, d),
                            byte[] b => sqlite3_bind_blob(stmt, i+1, b, b.Length, -1),
                            string s => sqlite3_bind_text(stmt, i+1, s, -1, -1),
                            _ => throw new InvalidOperationException("无效告警字段")
                        });
                }
                catch { Dispose(); throw; }
            }

            public bool Next()
            {
                int code = sqlite3_step(stmt);
                if (code == 100) return true;
                if (code != 101) Check(code);
                return false;
            }
            public string? Text(int index) => Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, index));
            public long Number(int index) => sqlite3_column_int64(stmt, index);
            public double Time(int index) => sqlite3_column_double(stmt, index);
            public bool IsInteger(int index) => sqlite3_column_type(stmt, index) == 1;
            public void Dispose()
            {
                if (stmt != 0) sqlite3_finalize(stmt);
                stmt = 0;
            }
        }

        public Row Query(string sql, params object?[] values) => new(db, sql, values);
        public void Exec(string sql, params object?[] values)
        {
            using var statement = Query(sql, values);
            statement.Next();
        }
        public bool Exists(string sql, params object?[] values)
        {
            using var statement = Query(sql, values);
            return statement.Next();
        }
        public bool HasEvents => Exists("SELECT 1 FROM sqlite_master WHERE type='table' AND name='events'");
    }

    static string AlertPath => Path.Combine(Dir, "alerts.sqlite3");
    static bool AlertId(string? id) => id?.Length == 32 && Regex.IsMatch(id, @"\A[0-9a-f]{32}\z");
    static string AlertTask(string? task) => task is "StartUp" or "Fight" or "Mall" or "Infrast" or "Recruit" or "Award"
        or "Roguelike" or "UserDataUpdate" or "Copilot" or "Reclamation" or "Depot" or "Custom" ? task : "Unknown";
    static string? AlertCode(string? code) => code is "bridge" or "authorization" or "verification" or "account" or "permission"
        or "version" or "resolution" or "screenshot" or "touch" or "stage" or "sanity" or "maintenance" or "config"
        or "connection" or "incomplete" or "hazards" or "active" or "profile_return_unconfirmed" ? code : null;
    static Arr AlertActions(string? kind) => kind switch {
        "task_failed" or "workflow_failed" or "needs_attention" or "stalled" => new Arr("maa_status", "maa_diagnose"),
        "progress_resumed" => new Arr("maa_status"),
        "bridge_unreachable" => new Arr("maa_doctor", "maa_status"),
        _ => throw new InvalidOperationException("未知告警类型")
    };

    sealed record Alert(string Kind, string Task, string Key, string? Receipt = null, string? Workflow = null,
                        long? IdleSeconds = null, string? Code = null);

    static void PublishAlert(Alert item, bool terminal = false)
    {
        _ = AlertActions(item.Kind);
        Require(item.Key.Length is > 0 and <= 4096, "需要有效的告警去重键");
        byte[] dedup = SHA256.HashData(Encoding.UTF8.GetBytes(item.Key));
        using var db = new AlertDb(true);
        db.Exec("""
            CREATE TABLE IF NOT EXISTS events (
                id INTEGER PRIMARY KEY AUTOINCREMENT, dedup BLOB NOT NULL UNIQUE,
                created REAL NOT NULL, kind TEXT NOT NULL, task TEXT NOT NULL,
                workflow_id TEXT, receipt_id TEXT, idle_seconds INTEGER, code TEXT
            )
            """);
        if (db.Exists("SELECT 1 FROM events WHERE dedup=?", dedup)) return;
        string? workflow = AlertId(item.Workflow) ? item.Workflow : null;
        string? receipt = AlertId(item.Receipt) ? item.Receipt : null;
        if (terminal && item.Kind == "task_failed" && workflow != null && receipt != null &&
            db.Exists("SELECT 1 FROM events WHERE kind='task_failed' AND workflow_id=? AND receipt_id=? LIMIT 1", workflow, receipt)) return;
        db.Exec("""
            INSERT INTO events (dedup,created,kind,task,workflow_id,receipt_id,idle_seconds,code)
            VALUES (?,?,?,?,?,?,?,?)
            """, dedup, Now(), item.Kind, AlertTask(item.Task), workflow, receipt,
            item.IdleSeconds is >= 0 ? item.IdleSeconds : null, AlertCode(item.Code));
        db.Exec("DELETE FROM events WHERE id<=last_insert_rowid()-512");
        db.Exec("COMMIT");
    }

    static void TerminalEvent(Obj job)
    {
        string state = Str(job, "state"), workflow = Str(job, "id");
        if (state is not ("failed" or "needs_attention") || !AlertId(workflow)) return;
        string receipt = Str(job, "receipt"), task = Str(job["request"], "task", "Unknown");
        string kind = state == "needs_attention" ? state :
            receipt.Length > 0 && Str(job, "failed_receipt") == receipt ? "task_failed" : "workflow_failed";
        string? code = ((job["diagnosis"] as Obj)?["diagnoses"] as Arr)?.OfType<Obj>()
            .Select(d => Str(d, "code")).FirstOrDefault(c => c is not ("" or "active"));
        if (Str(job,"scope")=="profiles" && ProfileReturn(job,ReadProgress(job))=="unconfirmed")
        {
            kind="needs_attention";
            code="profile_return_unconfirmed";
            receipt=""; // Do not attribute the interruption to the last successful queue.
        }
        string key = kind == "task_failed" ? $"receipt-failure:{receipt}:{workflow}:{task}" : "terminal:" + workflow;
        PublishAlert(new Alert(kind, task, key, receipt, workflow, Code: code), terminal: true);
    }

    static long LatestEvent()
    {
        if (!File.Exists(AlertPath)) return 0;
        using var db = new AlertDb(false);
        if (!db.HasEvents) return 0;
        using var row = db.Query("SELECT coalesce(max(id),0) FROM events");
        return row.Next() ? row.Number(0) : 0;
    }

    static Obj AlertPage(long after, string? workflow)
    {
        long low = 0, high = 0;
        var events = new Arr();
        bool more = false;
        if (File.Exists(AlertPath))
        {
            using var db = new AlertDb(false);
            if (db.HasEvents)
            {
                using (var bounds = db.Query("SELECT coalesce(min(id),0),coalesce(max(id),0) FROM events"))
                    if (bounds.Next()) { low = bounds.Number(0); high = bounds.Number(1); }
                using var rows = db.Query("""
                    SELECT id,created,kind,task,workflow_id,receipt_id,idle_seconds,code FROM events
                    WHERE id>?1 AND (?2 IS NULL OR workflow_id=?2) ORDER BY id LIMIT 65
                    """, after > high ? 0L : after, workflow);
                while (rows.Next())
                {
                    if (events.Count == 64) { more = true; break; }
                    var kind = rows.Text(2);
                    var item = new Obj {
                        ["id"] = rows.Number(0), ["created"] = rows.Time(1), ["kind"] = kind,
                        ["task"] = AlertTask(rows.Text(3)), ["actions"] = AlertActions(kind)
                    };
                    if (AlertId(rows.Text(4))) item["workflow_id"] = rows.Text(4);
                    if (AlertId(rows.Text(5))) item["receipt_id"] = rows.Text(5);
                    if (rows.IsInteger(6) && rows.Number(6) >= 0) item["idle_seconds"] = rows.Number(6);
                    if (AlertCode(rows.Text(7)) is string code) item["code"] = code;
                    events.Add(item);
                }
            }
        }
        return new Obj {
            ["ok"] = true, ["events"] = events, ["cursor_lost"] = after > high || after < low - 1,
            ["next_cursor"] = more ? events[^1]!["id"]!.GetValue<long>() : high
        };
    }

    static Obj WaitEvent(Obj p)
    {
        Require(p.All(kv => kv.Key is "after" or "timeout" or "workflow_id"), "未知告警参数");
        long after = 0;
        if (p.ContainsKey("after"))
            Require(p["after"] is JsonValue cursor && long.TryParse(cursor.ToJsonString(), NumberStyles.None,
                CultureInfo.InvariantCulture, out after), "after 必须是非负整数游标");
        int timeout = p.ContainsKey("timeout") ? Int(p, "timeout", -1) : 20;
        Require(timeout is >= 0 and <= 25, "timeout 必须是 0 到 25 之间的整数秒");
        string? workflow = p["workflow_id"] == null ? null : Str(p, "workflow_id");
        Require(workflow == null || AlertId(workflow), "workflow_id 必须是有效的工作流 ID");
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var page = AlertPage(after, workflow);
            var remaining = timeout - watch.Elapsed.TotalSeconds;
            if (((Arr)page["events"]!).Count != 0 || Flag(page, "cursor_lost") || remaining <= 0) return page;
            after = page["next_cursor"]!.GetValue<long>();
            Thread.Sleep(TimeSpan.FromSeconds(Math.Min(remaining, .2)));
        }
    }
}
