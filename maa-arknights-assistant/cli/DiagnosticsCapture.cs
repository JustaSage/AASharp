namespace AASharp;

internal static partial class Cli
{
    static readonly HashSet<string> CapturePresets = new(("General BlueStacks MuMuEmulator12 LDPlayer Androws AVD Nox XYAZ PC WSA " +
        "Compatible SecondResolution GeneralWithoutScreencapErr MuMuArm ModAVD").Split(' '));

    static Obj ReadDiagnosticJson(string path, int limit)
    {
        try
        {
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return new();
            using var file = OpenDiagnosticLog(path);
            if (file.Length > limit) return new();
            var bytes = new byte[(int)file.Length];
            file.ReadExactly(bytes);
            return JsonNode.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')) as Obj ?? new();
        }
        catch (Exception e) when (DiagnosticReadError(e)) { return new(); }
    }

    static (Obj settings, string root) CaptureSettings(string folder)
    {
        var config = ReadDiagnosticJson(Path.Combine(folder, "config", "gui.new.json"), 4 * 1024 * 1024);
        var profiles = config["Configurations"] as Obj;
        if (profiles?[Str(config, "Current")] is not Obj profile || profile["Gui"] is not Obj gui ||
            gui["ConnectSettings"] is not Obj connection) return (new(), "");
        var settings = new Obj();
        var extras = (connection["Extras"] as Obj)?["MuMuEmulator12"] as Obj ?? new();
        var preset = Str(connection, "Config");
        var touch = Str(connection, "TouchMode");
        if (CapturePresets.Contains(preset)) settings["connection_preset"] = preset;
        if (touch is "MiniTouch" or "MaaTouch" or "Adb" or "MaaFwAdb" or "ModAvdExtras" or "MumuExtras")
            settings["touch_mode"] = touch;
        if (extras["IsEnabled"] is JsonValue enabled && enabled.TryGetValue<bool>(out var on))
            settings["mumu_extras_enabled"] = on;
        if (extras["EnableBridgeConnection"] is JsonValue bridge && bridge.TryGetValue<bool>(out var bridgeOn))
            settings["bridge_connection"] = bridgeOn;
        int index = Int(extras, "InstanceIndex", -1);
        if (index is >= 0 and < 1000000) settings["instance_index"] = index;
        if (settings.Count > 0) settings["source"] = "config/gui.new.json";
        return (settings, Str(extras, "EmulatorPath"));
    }

    static bool LocalCaptureRoot(string raw) =>
        raw.Length is > 3 and <= 1024 && Regex.IsMatch(raw, @"^[A-Za-z]:[\\/]") &&
        !raw.Split('\\', '/').Contains("..") && Path.IsPathFullyQualified(raw);

    static bool? ReadKeepAlive(string root, string initialized, int? index, int? portIndex, int observed)
    {
        try
        {
            if (!LocalCaptureRoot(root) || !LocalCaptureRoot(initialized) || index is null || index != observed ||
                (portIndex.HasValue && index != portIndex) ||
                !Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).Equals(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(initialized)), StringComparison.OrdinalIgnoreCase))
                return null;
            var vms = new DirectoryInfo(Path.Combine(root, "vms"));
            for (var ancestor = vms; ancestor != null; ancestor = ancestor.Parent)
                if (ancestor.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            DirectoryInfo? chosen = null;
            int count = 0;
            var pattern = new Regex($@"^MuMuPlayer-\d{{1,3}}\.\d{{1,3}}-{index}\z", RegexOptions.IgnoreCase);
            foreach (var item in vms.EnumerateFileSystemInfos())
            {
                if (++count > 512) return null;
                if (!pattern.IsMatch(item.Name)) continue;
                if (chosen != null || item is not DirectoryInfo dir || item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return null;
                chosen = dir;
            }
            if (chosen == null) return null;
            var configs = new DirectoryInfo(Path.Combine(chosen.FullName, "configs"));
            if (configs.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var data = ReadDiagnosticJson(Path.Combine(configs.FullName, "customer_config.json"), 256 * 1024);
            var node = (data["customer"] as Obj)?["app_keptlive"];
            bool? state = node is JsonValue value && value.TryGetValue<bool>(out var flag) ? flag :
                Str(data["customer"], "app_keptlive") switch { "true" => true, "false" => false, _ => null };
            if (state is null) return null;
            if ((data["setting"] as Obj)?["other_setting"] is Obj mirror && mirror.ContainsKey("app_keptlive") &&
                mirror["app_keptlive"]?.ToString() != (state.Value ? "1" : "0")) return null;
            return state;
        }
        catch (Exception e) when (DiagnosticReadError(e)) { return null; }
    }

    sealed class CaptureEvidence
    {
        public Obj Data { get; } = new() { ["state"] = "unknown" };
        public string Root = "";
        public int? InitializedIndex, PortIndex;
        const string Callback = "Assistant::append_callback | ConnectionInfo ";

        void Reset()
        {
            Data.Clear();
            Data["state"] = "unknown";
            Root = "";
            InitializedIndex = PortIndex = null;
        }

        void ClearSelection()
        {
            foreach (var key in new[] { "selected_method", "cost_ms", "method_observed_at", "capture_error", "mumu_benchmark" })
                Data.Remove(key);
        }

        void Select(string method, int cost, string stamp)
        {
            ClearSelection();
            string state = method switch {
                "UnknownYet" => "capture_failed", "MumuExtras" => "enhanced_selected",
                "RawByNc" or "RawWithGzip" or "Encode" => "adb_selected",
                "ModAvdExtras" or "LDExtras" => "other_selected", _ => "unknown"
            };
            Data["state"] = state;
            if (state == "capture_failed") Data["capture_error"] = "no_method_available";
            else if (state != "unknown")
            {
                Data["selected_method"] = method;
                Data["method_observed_at"] = stamp;
                if (cost is >= 0 and < 10000000) Data["cost_ms"] = cost;
            }
        }

        void Failed()
        {
            ClearSelection();
            Data["state"] = "capture_failed";
            Data["capture_error"] = "ScreencapFailed";
        }

        void Input(string status)
        {
            Data["input_status"] = status;
            Data["input_ready"] = status == "ready";
        }

        bool ConsumeCallback(string body, string stamp)
        {
            try
            {
                if (JsonNode.Parse(body) is not Obj cb) return false;
                var d = cb["details"] as Obj ?? new();
                switch (Str(cb, "what"))
                {
                    case "Connected":
                        if (CapturePresets.Contains(Str(d, "config"))) Data["connection_preset"] = Str(d, "config");
                        break;
                    case "FastestWayToScreencap":
                        Select(Str(d, "method"), Int(d, "cost", -1), stamp);
                        if ((d["alternatives"] as Arr)?.OfType<Obj>().FirstOrDefault(a => Str(a, "method") == "MumuExtras") is Obj alt)
                        {
                            var cost = Str(alt, "cost");
                            if (cost == "???") Data["mumu_benchmark"] = "failed";
                            else if (Regex.IsMatch(cost, @"^\d{1,7}\z")) Data["mumu_benchmark"] = "succeeded";
                        }
                        break;
                    case "MuMuExtrasInputStatus" when d["available"] is JsonValue v && v.TryGetValue<bool>(out bool available):
                        Input(available ? "ready" : Flag(d, "deferred") ? "deferred" : "unavailable");
                        break;
                    case "ScreencapFailed": Failed(); break;
                    case "Disconnect" or "Reconnecting" or "Reconnected": Reset(); break;
                    default: return false;
                }
                return true;
            }
            catch (Exception e) when (DiagnosticReadError(e)) { return false; }
        }

        public void Consume(string body, string stamp)
        {
            body = body.Trim();
            Match m;
            if (body is "MaaCore Process Start" or "asst::Assistant::connect | enter") Reset();
            else if (body == "asst::MumuController::connect | enter")
            {
                Data["mumu_controller"] = true;
                Data["state"] = "enhancement_attempted";
            }
            else if (body.StartsWith("Successfully loaded MuMu external renderer library from:", StringComparison.Ordinal))
            {
                Data["renderer_loaded"] = true;
                if (Str(Data, "state") == "unknown") Data["state"] = "enhancement_attempted";
            }
            else if ((m = Regex.Match(body, @"^MuMuManager version\[version=([0-9]{1,5}(?:\.[0-9]{1,5}){1,4})\] \[supported=([01])\]")).Success)
            {
                Data["manager_version"] = m.Groups[1].Value;
                Data["manager_supported"] = m.Groups[2].Value == "1";
            }
            else if ((m = Regex.Match(body, @"^\[port_str=\d+\] \[port=\d+\] \[mumu_index=([0-9]{1,6})\]")).Success)
            {
                PortIndex = int.Parse(m.Groups[1].Value);
                Data["instance_index"] = PortIndex.Value;
            }
            else if ((m = Regex.Match(body, @"^\[mumu_path_=([^\]]{1,1024})\] \[mumu_inst_index_=([0-9]{1,6})\]")).Success)
            {
                Root = m.Groups[1].Value;
                InitializedIndex = int.Parse(m.Groups[2].Value);
                Data["instance_index"] = InitializedIndex.Value;
            }
            else if ((m = Regex.Match(body, @"^MuMu display id\[id=([0-9]{1,6})\] \[package_name_=([^\]]{1,128})\]")).Success)
            {
                Data["display_id"] = int.Parse(m.Groups[1].Value);
                Data["display_target"] = "package";
                Data.Remove("display_client");
                string? client = m.Groups[2].Value switch {
                    "com.hypergryph.arknights" => "Official", "com.hypergryph.arknights.bilibili" => "Bilibili",
                    "com.YoStarEN.Arknights" => "YoStarEN", "com.YoStarJP.Arknights" => "YoStarJP",
                    "com.YoStarKR.Arknights" => "YoStarKR", "tw.txwy.and.arknights" => "txwy", _ => null
                };
                if (client != null) Data["display_client"] = client;
            }
            else if (body.StartsWith("Failed to get display id for package, try default") ||
                     body.StartsWith("Failed to get display id, fallback to 0") ||
                     body.StartsWith("get_display_id_func_ is null, fallback to 0"))
            {
                Data.Remove("display_id");
                Data.Remove("display_client");
                Data["display_target"] = "fallback";
            }
            else if (body.StartsWith("MuMu extras input is ready")) Input("ready");
            else if (body.StartsWith("MuMu extras input is not available, fallback to minitouch")) Input("fallback_minitouch");
            else if (body == "Try to find the fastest way to screencap")
            {
                ClearSelection();
                Data["state"] = Flag(Data, "renderer_loaded") || Flag(Data, "mumu_controller") ? "enhancement_attempted" : "unknown";
            }
            else if ((m = Regex.Match(body, @"^The fastest way is (\w+)\s*, cost:\s*(\d{1,20}) ms\s*$")).Success)
                Select(m.Groups[1].Value, int.TryParse(m.Groups[2].Value, out int cost) ? cost : -1, stamp);
            else if (body == "asst::Controller::get_image screencap failed!") Failed();
            else if (!body.StartsWith(Callback, StringComparison.Ordinal) || !ConsumeCallback(body[Callback.Length..], stamp)) return;
            Data["observed_at"] = stamp;
        }
    }

    static readonly Regex CaptureRecord = new(
        @"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})\]\[\w+\]\[Px([0-9]{1,10})\]\[Tx\d+\]\s*(.*)$");

    static Obj CaptureDiagnostic(Obj gui)
    {
        if (Str(gui, "platform") != "windows") return new Obj { ["state"] = "unsupported" };
        var result = new Obj { ["state"] = "unknown", ["app_keep_alive"] = null };
        if (DiagnosticFolder(gui) is not string folder) return result;
        var (settings, root) = CaptureSettings(Str(gui, "maa_dir"));
        if (settings.Count > 0) result["settings"] = settings;
        int pid = Int(gui, "pid");
        if (gui["pid"] is not null && pid <= 0) return result;
        result["scope"] = pid <= 0 ? "last_logged" : "process_log";
        try
        {
            var lines = TailLines(Path.Combine(folder, "asst.log"), DiagnosticTailLimit);
            if (pid <= 0)
            {
                foreach (var line in lines.Reverse())
                    if (line.Length <= 16384 && int.TryParse(CaptureRecord.Match(line).Groups[2].Value, out pid)) break;
                if (pid <= 0) return result;
            }
            var evidence = new CaptureEvidence();
            foreach (string line in lines)
            {
                if (line.Length > 16384) continue;
                var m = CaptureRecord.Match(line);
                if (m.Success && int.TryParse(m.Groups[2].Value, out int id) && id == pid)
                    evidence.Consume(m.Groups[3].Value, m.Groups[1].Value);
            }
            var data = evidence.Data;
            string stamp = Str(data, "observed_at");
            if (!DateTime.TryParseExact(stamp, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                return result;
            result["observed_at"] = stamp;
            result["source"] = "debug/asst.log";
            if ((DateTime.Now - at).TotalSeconds is < -300 or > 86400)
            {
                result["freshness"] = "historical";
                return result;
            }
            if (Str(settings, "connection_preset") == "MuMuEmulator12" && Str(data, "connection_preset") == "MuMuEmulator12")
            {
                bool? keep = ReadKeepAlive(root, evidence.Root, evidence.InitializedIndex, evidence.PortIndex, Int(data, "instance_index", -1));
                if (keep != null)
                {
                    result["app_keep_alive"] = keep.Value;
                    result["app_keep_alive_source"] = "MuMu vms/<instance>/configs/customer_config.json#customer.app_keptlive";
                }
            }
            foreach (var pair in data) result[pair.Key] = pair.Value?.DeepClone();
            result["freshness"] = "recent";
        }
        catch (Exception e) when (DiagnosticReadError(e)) { }
        return result;
    }

    static Arr CaptureFindings(Obj cap)
    {
        var notes = new Arr();
        if (Flag(cap, "app_keep_alive") && Str(cap["settings"], "connection_preset") == "MuMuEmulator12")
        {
            if (Str(cap["settings"], "touch_mode") is not ("" or "MumuExtras"))
                notes.Add("当前实例开启保活，但配置仍为普通触控。v6.23.3 在检测到这个组合时会停止。");
            else if (Str(cap, "input_status") is "unavailable" or "fallback_minitouch")
                notes.Add("保活开启，本次连接的增强触控未就绪，不能确认可操作游戏。");
        }
        if (Str(cap, "input_status") == "deferred") notes.Add("本次连接还在等待游戏渲染，当前不能判定触控不受支持。");
        if (Str(cap, "display_target") == "fallback") notes.Add("MAA 未命中游戏显示屏，预览可能为桌面。确认游戏正在目标实例运行，然后用原生截图测试核对画面。");
        if (Flag(cap["settings"], "mumu_extras_enabled") && Str(cap, "state") == "adb_selected")
            notes.Add("保存的截图增强已开启，但本次记录选中了 ADB。请核对安装路径、实例和本轮日志。");
        return notes;
    }

    static Obj CaptureReport()
    {
        if (!OperatingSystem.IsWindows()) return new Obj { ["ok"] = true, ["state"] = "unsupported", ["installations"] = new Arr() };
        string? shared = null;
        string registration;
        var known = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        try
        {
            shared = AppPath();
            registration = shared == null ? "unset" : "valid";
            if (shared != null) known[shared] = [];
        }
        catch (Exception e) when (DiagnosticReadError(e)) { registration = "unavailable"; }
        bool complete = true;
        try
        {
            using var self = Process.GetCurrentProcess();
            foreach (var proc in Process.GetProcessesByName("MAA"))
            {
                using (proc)
                try
                {
                    if (proc.SessionId != self.SessionId) continue;
                    string? path = proc.MainModule?.FileName;
                    if (path == null) { complete = false; continue; }
                    if (!Path.GetFileName(path).Equals("MAA.exe", StringComparison.OrdinalIgnoreCase)
                        || !File.Exists(Path.ChangeExtension(path, ".dll"))) continue;
                    if (!known.TryGetValue(path, out var ids)) known[path] = ids = [];
                    ids.Add(proc.Id);
                }
                catch (Exception e) when (DiagnosticReadError(e) || e is System.ComponentModel.Win32Exception) { complete = false; }
            }
        }
        catch (Exception e) when (DiagnosticReadError(e) || e is System.ComponentModel.Win32Exception) { complete = false; }
        var installations = new Arr();
        foreach (var (exe, ids) in known)
        foreach (int id in ids.DefaultIfEmpty())
        {
            var snapshot = new Obj { ["platform"] = "windows", ["maa_dir"] = Path.GetDirectoryName(exe), ["pid"] = id == 0 ? null : id };
            var capture = CaptureDiagnostic(snapshot);
            installations.Add(new Obj {
                ["app"] = exe, ["registered"] = registration == "unavailable" ? null : exe.Equals(shared, StringComparison.OrdinalIgnoreCase),
                ["running"] = id != 0 ? true : complete ? false : null, ["pid"] = snapshot["pid"]?.DeepClone(),
                ["capture"] = capture, ["findings"] = CaptureFindings(capture)
            });
        }
        return new Obj { ["ok"] = true, ["registration"] = registration, ["running_scan"] = complete ? "complete" : "unavailable",
            ["installations"] = installations, ["guidance"] = CaptureGuide, ["sources"] = CaptureSources() };
    }
}
