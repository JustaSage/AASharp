// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // Commands are deliberately private. Public callers can only select an instance
    // and a supported game, never a manager verb, shell command or arbitrary package.
    sealed class MuMuProvider : IEmulatorProvider
    {
        readonly string manager, adb, root;
        readonly Obj request;
        readonly Obj? gui, pin;
        readonly Func<string[], int, string> run;
        readonly Func<string, string, bool> ready;
        readonly Func<string, string, HashSet<string>> clients;
        readonly Action<int> pause;
        readonly Action verifyAdb;
        readonly string version;
        readonly bool engineOption;

        internal MuMuProvider(string manager, Obj p, Obj? gui, Obj? pin,
            Func<string[], int, string> run, Func<string, string, bool> ready,
            Func<string, string, HashSet<string>> clients, Action<int> pause, Action? verifyAdb = null)
        {
            this.manager = manager;
            this.gui = gui;
            this.pin = pin;
            request = p;
            this.run = run;
            this.ready = ready;
            this.clients = clients;
            this.pause = pause;
            string dir = Path.GetDirectoryName(manager)!;
            adb = Path.Combine(dir, "adb.exe");
            root = Path.GetFileName(dir).ToLowerInvariant() is "nx_main" or "shell"
                ? Path.GetDirectoryName(dir)! : dir;
            this.verifyAdb = verifyAdb ?? (() => { });
            version = Str(JsonReply(["version"]), "version");
            if (!Regex.IsMatch(version, @"\A\d{1,5}(?:\.\d{1,5}){1,4}\z"))
                throw new EmulatorError("MANAGER_UNSUPPORTED", "无法确定 MuMuManager 版本");
            string help = run(["control","--help"], 10);
            engineOption = help.Contains("-ver,") && help.Contains("--version");
            if (!help.Contains("launch") || !help.Contains("app") || !help.Contains("--vmindex"))
                throw new EmulatorError("MANAGER_UNSUPPORTED", "该管理器缺少实例或应用控制能力");
        }

        internal static MuMuProvider Open(string path, Obj p, Obj? gui, Obj? pin)
        {
            if (Path.GetFileName(path).ToLowerInvariant() is not ("mumumanager.exe" or "mumu-cli.exe")
                || !EmulatorWindows.Trusted(path, false))
                throw new EmulatorError("MANAGER_UNVERIFIED", "MuMu 管理器路径或网易数字签名无法核验");
            return new MuMuProvider(path, p, gui, pin, (args, seconds) => EmulatorWindows.Execute(path, args, seconds),
                AdbReady, AndroidClients, Thread.Sleep, () =>
                {
                    if (!EmulatorWindows.Trusted(Path.Combine(Path.GetDirectoryName(path)!, "adb.exe"), true))
                        throw new EmulatorError("ADB_UNVERIFIED", "无法核实该实例配套的 ADB，未选择其他 ADB");
                });
        }

        Obj JsonReply(string[] args, int seconds = 12)
        {
            var result = JsonNode.Parse(run(args, seconds), documentOptions:new() { AllowDuplicateProperties = false }) as Obj
                ?? throw new EmulatorError("MANAGER_INVALID", "实例管理器返回了无法解析的结果");
            if (result.ContainsKey("errcode") && Int(result, "errcode", -1) != 0 ||
                result.ContainsKey("error_code") && Int(result, "error_code", -1) != 0)
                throw new EmulatorError("MANAGER_ERROR", "MuMu 已报告命令失败，请检查实例状态");
            return result;
        }

        internal static List<Obj> Parse(Obj data)
        {
            List<Obj> rows = [];
            foreach (var (key, value) in data)
            {
                if (!Regex.IsMatch(key, @"\A(?:0|[1-9][0-9]{0,5})\z") || value is not Obj raw
                    || raw["index"]?.ToString() != key)
                    throw new EmulatorError("MANAGER_INVALID", "MuMu 实例索引无效");
                int id = int.Parse(key, CultureInfo.InvariantCulture);
                var row = new Obj { ["index"] = id, ["state"] = "unknown" };
                rows.Add(row);
                var android = Str(raw,"android_version");
                if (Regex.IsMatch(android, @"\A[0-9]{1,3}(?:\.[0-9]{1,3}){0,2}\z")) row["android_version"] = android;
                var created = raw["created_timestamp"]?.ToString() ?? "";
                if (Regex.IsMatch(created, @"\A[1-9][0-9]{0,18}\z")) row["created"] = created;
                if (raw.ContainsKey("error_code") && Int(raw,"error_code",-1) != 0) continue;
                if (raw.ContainsKey("launch_err_code") && Int(raw,"launch_err_code",-1) != 0)
                {
                    row["state"] = "start_failed";
                    continue;
                }
                if (raw["is_process_started"] is not JsonValue process || !process.TryGetValue<bool>(out bool up) ||
                    raw["is_android_started"] is not JsonValue boot || !boot.TryGetValue<bool>(out bool loaded)) continue;
                if (!up) { if (!loaded) row["state"]="stopped"; continue; }
                if (Int(raw,"pid") > 0) row["vm_pid"] = Int(raw,"pid");
                row["state"] = loaded ? "endpoint_unknown" : "starting";
                int port = Int(raw,"adb_port");
                if (Str(raw,"adb_host_ip") == "127.0.0.1" && port is >= 1 and <= 65535)
                {
                    row["address"] = "127.0.0.1:" + port;
                    if (loaded) row["state"] = "running";
                }
            }
            foreach (var group in rows.Where(r => r.ContainsKey("address")).GroupBy(r => Str(r,"address")).Where(g => g.Count() > 1))
                foreach (var row in group) { row.Remove("address"); row["state"] = "endpoint_conflict"; }
            rows.Sort((a,b) => Int(a,"index").CompareTo(Int(b,"index")));
            return rows;
        }

        List<Obj> Rows() => Parse(JsonReply(["info","-v","all"]));

        static bool SameInstance(Obj row, Obj pin) => Int(row,"index",-1) == Int(pin,"index",-2) &&
            (!pin.ContainsKey("created") || Str(row,"created") == Str(pin,"created")) &&
            (!pin.ContainsKey("android_version") || Str(row,"android_version") == Str(pin,"android_version"));

        Obj? Choose(List<Obj> rows)
        {
            if (pin != null)
            {
                var match = rows.SingleOrDefault(row => SameInstance(row,pin));
                if (match == null || !EqualPath(Str(pin,"manager"),manager) ||
                    !EqualPath(Str(pin,"adb"),adb) || (gui != null && !DeviceMatches(pin,gui)))
                    throw new EmulatorError("TARGET_CHANGED", "已绑定的 MuMu 实例或 MAA 配置发生变化，请重新确认目标");
                return match;
            }
            if (request.ContainsKey("index"))
                return rows.SingleOrDefault(r => Int(r,"index") == Int(request,"index"))
                    ?? throw new EmulatorError("INDEX_NOT_FOUND", "指定的 MuMu 索引不存在");
            if (rows.Count == 0) return null;
            if (Str(gui,"address") != "" && !Flag(gui,"auto_detect") && !Flag(gui,"detect_once"))
            {
                var match = rows.SingleOrDefault(r => Str(r,"address") == Str(gui,"address"));
                if (match != null && (Str(gui,"adb") == "" || EqualPath(Str(gui,"adb"),adb))) return match;
                // A stopped VM has no authoritative port. Never derive its index from an old port.
                if (rows.Count == 1 && Str(rows[0],"state") == "stopped" && EqualPath(Str(gui,"adb"),adb)) return rows[0];
                throw new EmulatorError("SELECTION_REQUIRED", "未能唯一匹配 MAA 指定的实例，请核对索引");
            }
            return rows.Count == 1 ? rows[0] : null;
        }

        Obj Describe(List<Obj> rows, Obj? selected)
        {
            string state = selected != null ? "selected" : rows.Count == 0 ? "no_instances" : "selection_required";
            return new Obj { ["ok"]=true, ["provider"]="mumu", ["manager"]=manager, ["version"]=version,
                ["instances"]=new Arr(rows.Select(row => row.DeepClone()).ToArray()),
                ["selected"]=selected?.DeepClone(), ["state"]=state, ["code"]=state.ToUpperInvariant() };
        }

        public Obj Inventory()
        {
            var rows = Rows();
            return Describe(rows, Choose(rows));
        }

        Obj Refresh(Obj target, bool requireEndpoint)
        {
            var row = Rows().SingleOrDefault(r => SameInstance(r, target));
            if (row == null || (requireEndpoint && (Str(row, "state") != "running" ||
                Str(row,"address") != Str(target,"address") || Int(target,"vm_pid") != Int(row,"vm_pid"))))
                throw new EmulatorError("TARGET_CHANGED", "MuMu 目标、进程或端口已改变，未继续操作");
            return row;
        }

        static string Id(Obj row) => Int(row,"index").ToString(CultureInfo.InvariantCulture);

        Obj WaitReady(Obj selected, bool launch, Action? cancel)
        {
            Obj row = selected;
            bool started = false, previousProcess = false;
            var timer = Stopwatch.StartNew();
            double nextConnect = 0;
            for (int i = 0; i < 120 && timer.Elapsed.TotalSeconds < 150; i++)
            {
                cancel?.Invoke();
                switch (Str(row, "state"))
                {
                    case "stopped":
                        if (!launch || previousProcess) throw new EmulatorError("MANUAL_START_REQUIRED", "指定实例已停止，请从 MuMu 核对启动状态");
                        if (!started)
                        {
                            string major = Str(row,"android_version").Split('.')[0];
                            string[] engine = engineOption && major is "12" or "15" ? ["-ver", major] : [];
                            JsonReply(["control","-v",Id(row),..engine,"launch"], 40);
                            started = true;
                        }
                        break;
                    case "starting" or "endpoint_unknown":
                        previousProcess = true;
                        if (!launch) throw new EmulatorError("STARTING", "指定实例尚未完成启动，或本机端口不可用");
                        break;
                    case "running":
                        previousProcess = true;
                        var addr = Str(row, "address");
                        if (ready(adb, addr)) return Refresh(row, true);
                        if (!launch) throw new EmulatorError("ADB_NOT_READY", "目标 ADB 连接或 Android 尚未就绪");
                        if (timer.Elapsed.TotalSeconds >= nextConnect)
                        {
                            Refresh(row, true);
                            AdbRun(adb,"connect",addr);
                            nextConnect = timer.Elapsed.TotalSeconds + 10;
                        }
                        break;
                    case "endpoint_conflict": throw new EmulatorError("ENDPOINT_CONFLICT", "不同实例共用一个端口，无法安全连接");
                    case "start_failed": throw new EmulatorError("START_FAILED", "MuMu 报告启动错误，请在官方多开器检查虚拟化及系统提示");
                    default: throw new EmulatorError("UNKNOWN_INSTANCE", "MuMu 实例状态缺失或异常");
                }
                pause(Math.Min(2000, 350 + 150*i));
                row = Refresh(selected, false);
            }
            throw new EmulatorError("BOOT_TIMEOUT", "指定实例未在时限内完成 Android 和 ADB 启动，未重发启动命令");
        }

        string App(Obj target)
        {
            var reply = JsonReply(["control","-v",Id(target),"app","info","-pkg",Str(target,"package")]);
            string state = Str(reply,"state");
            return state is "running" or "stopped" or "not_installed" ? state
                : throw new EmulatorError("PACKAGES_UNKNOWN", "MuMu 未返回明确的游戏安装状态");
        }

        // Only use running, unambiguous instances as evidence. A stopped or
        // inaccessible instance could contain the same client. Never start it
        // just to break a tie or list unrelated installed apps.
        Obj? UniqueInstalled(List<Obj> rows, Action? cancel)
        {
            if (rows.Count is < 2 or > 8 || rows.Any(r => Str(r,"state") != "running")) return null;
            string client = Str(request, "client");
            IEnumerable<string> packages = client == "" ? EmulatorGames.Values : [EmulatorGames[client]];
            Obj? match = null;
            foreach (var row in rows)
            {
                foreach (var package in packages)
                {
                    cancel?.Invoke();
                    if (App(new Obj { ["index"]=Int(row,"index"), ["package"]=package }) == "not_installed") continue;
                    if (match != null) return null;
                    match = row;
                    break;
                }
            }
            if (match != null && !JsonNode.DeepEquals(JsonSerializer.SerializeToNode(rows), JsonSerializer.SerializeToNode(Rows())))
                throw new EmulatorError("TARGET_CHANGED", "核对游戏包时实例清单发生改变");
            return match;
        }

        public Obj Prepare(bool launch, bool openGame, Action? cancel)
        {
            var rows = Rows();
            var selected = Choose(rows);
            // An explicit index must not launch a different VM before the
            // later connection binding check can refuse an unapproved switch.
            if (launch && !Flag(request,"replace") && gui!=null &&
                (Str(gui,"address")!="" || Str(gui,"adb")!="") &&
                (request.ContainsKey("index") || request.ContainsKey("manager") || request.ContainsKey("client")))
            {
                var bound=pin ?? DevicePin(gui);
                bool same=selected!=null && (bound!=null
                    ? SameInstance(selected,bound) && EqualPath(Str(bound,"manager"),manager) && DeviceMatches(bound,gui)
                    : Str(gui,"address")!="" && Str(selected,"address")==Str(gui,"address"));
                if (!same || !EqualPath(Str(gui,"adb"),adb) || Str(request,"client",Str(gui,"client"))!=Str(gui,"client"))
                    throw new EmulatorError("BINDING_CONFLICT","所选实例与已有连接不符，未启动或安装游戏");
            }
            if (request["expected_created"] != null &&
                (selected == null || Str(selected, "created") != Str(request, "expected_created")))
                throw new EmulatorError("TARGET_CHANGED", "原来的 MuMu 实例已变化，未启动或创建实例");
            if (selected == null && launch && Str(gui,"address") == "") selected = UniqueInstalled(rows,cancel);
            if (selected == null && launch && Flag(request,"create") && rows.Count == 0)
            {
                cancel?.Invoke();
                if (Rows().Count != 0) throw new EmulatorError("TARGET_CHANGED", "实例清单已改变，请重新盘点");
                JsonReply(["create","-n","1"], 180);
                rows = Rows();
                selected = Choose(rows);
            }
            if (selected == null)
            {
                var failure = EmulatorFailure(rows.Count == 0 ? "NO_INSTANCES" : "SELECTION_REQUIRED",
                    rows.Count == 0 ? "没有可用的 MuMu 实例" : "请选择 MuMu 实例，未批量启动其他设备");
                failure["instances"] = Describe(rows, null)["instances"]?.DeepClone();
                return failure;
            }
            verifyAdb();
            var device = WaitReady(selected,launch,cancel);
            int index = Int(device, "index");
            device["provider"] = "mumu";
            device["manager"] = manager;
            device["root"] = root;
            device["adb"] = adb;
            device["keep_alive"] = ReadKeepAlive(root,root,index,null,index);
            string client = Str(request,"client", Str(gui,"address") == "" || Flag(gui,"auto_detect") ||
                Flag(gui,"detect_once") ? "" : Str(gui,"client"));
            var installed = clients(adb, Str(device,"address"));
            var choice = SetGame(device, client, installed);
            if (!Flag(choice,"ok")) return choice;
            Refresh(device,true);
            string state = App(device);
            if ((state == "not_installed") != (Str(device, "game") == "missing"))
                throw new EmulatorError("PACKAGES_UNKNOWN", "MuMu 和 Android 的游戏包信息不一致");
            if (openGame && state == "stopped")
            {
                cancel?.Invoke();
                Refresh(device,true);
                JsonReply(["control","-v",Id(device),"app","launch","-pkg",Str(device,"package")], 30);
                var timer = Stopwatch.StartNew();
                for (int i = 0; i < 45 && timer.Elapsed.TotalSeconds < 60 && state != "running"; i++)
                {
                    cancel?.Invoke();
                    pause(1000);
                    Refresh(device,true);
                    state = App(device);
                }
                if (state != "running") throw new EmulatorError("APP_STARTING", "游戏仍未启动完成，未重复发出启动请求");
            }
            Refresh(device,true);
            device["app_state"] = state;
            return device;
        }

        public Obj Install(Obj target, string apk)
        {
            verifyAdb();
            Refresh(target, true);
            if (!EqualPath(adb, Str(target,"adb")) || !ready(adb, Str(target, "address")) ||
                clients(adb,Str(target,"address")).Contains(Str(target,"client")) || App(target) != "not_installed")
                throw new EmulatorError("TARGET_CHANGED", "安装前设备状态或现有客户端已改变");
            Refresh(target, true);
            JsonReply(["control","-v",Id(target),"app","install","-apk",apk], 300);
            for (int i = 0; i < 30; i++)
            {
                Refresh(target,true);
                if (App(target) != "not_installed" && clients(adb,Str(target,"address")).Contains(Str(target,"client")))
                {
                    Refresh(target,true);
                    return new Obj { ["ok"]=true, ["state"]="installed", ["code"]="GAME_INSTALLED" };
                }
                pause(1500);
            }
            throw new EmulatorError("INSTALL_UNVERIFIED", "应用安装尚未核实，请检查原操作状态，勿重复安装");
        }
    }
}
