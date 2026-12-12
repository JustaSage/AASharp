// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
// MuMuManager info/control contract: https://mumu.163.com/help/20240807/40912_1170006.html
using System.ComponentModel;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    static readonly Dictionary<string, string> EmulatorGames = new(AccountPackages)
    {
        ["YoStarEN"] = "com.YoStarEN.Arknights", ["YoStarJP"] = "com.YoStarJP.Arknights"
    };

    sealed class EmulatorError(string code, string message) : Exception(message)
    {
        internal string Code => code;
    }

    static Obj EmulatorFailure(string code, string message) => new()
    {
        ["ok"] = false, ["code"] = code, ["state"] = code.ToLowerInvariant(), ["stage"] = "emulator",
        ["requires_user"] = code is "MANAGER_SELECTION_REQUIRED" or "SELECTION_REQUIRED" or "CLIENT_REQUIRED" or
            "ADB_UNAUTHORIZED" or "PERMISSION_DENIED" or "MANAGER_UNVERIFIED" or "ADB_UNVERIFIED" or
            "TARGET_CHANGED" or "MANUAL_START_REQUIRED" or "START_FAILED",
        ["retryable"] = code is "ADB_NOT_READY" or "STARTING" or "APP_STARTING",
        ["message"] = message, ["error"] = message
    };

    static Obj EmulatorResult(Func<Obj> operation)
    {
        try { return operation(); }
        catch (EmulatorError e) { return EmulatorFailure(e.Code, e.Message); }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException ||
                                  e is Win32Exception { NativeErrorCode: 5 or 740 or 1260 })
        { return EmulatorFailure("PERMISSION_DENIED", "当前宿主不允许该操作，请保留现有安全设置"); }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or TimeoutException
                                  or JsonException or Win32Exception or CryptographicException or NotSupportedException)
        { return EmulatorFailure("QUERY_FAILED", "无法安全核实模拟器状态，请检查实例管理器和设备连接"); }
    }

    interface IEmulatorProvider
    {
        Obj Inventory();
        Obj Prepare(bool launch, bool openGame, Action? cancel);
    }

    static string BindingPath(Obj gui)
    {
        string key = Path.TrimEndingDirectorySeparator(Str(gui, "maa_dir")).ToUpperInvariant() + "\n" + Str(gui, "profile");
        return Path.Combine(Dir, "emulator-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) + ".json");
    }

    static bool EqualPath(string a, string b) => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
        && Path.IsPathFullyQualified(a) && Path.IsPathFullyQualified(b)
        && StringComparer.OrdinalIgnoreCase.Equals(Path.GetFullPath(a), Path.GetFullPath(b));

    static bool DeviceMatches(Obj device, Obj gui) => Str(gui, "connection") == "adb"
        && EqualPath(Str(device,"adb"), Str(gui,"adb")) && Str(device,"address") == Str(gui,"address")
        && Str(device,"client") == Str(gui,"client");

    static void RememberEmulator(Obj device, Obj gui)
    {
        if (Str(device, "provider") != "mumu") return;
        Require(Flag(device,"ok") && DeviceMatches(device, gui) && Str(gui,"maa_dir") != "" &&
            Str(gui,"profile") != "" && Int(device,"index",-1) >= 0, "当前配置与目标设备不一致，未保存绑定");
        var pin = new Obj();
        foreach (var k in new[] { "manager", "index", "created", "android_version", "adb", "address", "client" })
            pin[k] = device[k]?.DeepClone();
        Atomic(BindingPath(gui), pin);
    }

    static Obj? DevicePin(Obj? gui) => gui is null || Str(gui,"maa_dir") == "" || Str(gui,"profile") == ""
        ? null : ReadObject(BindingPath(gui), 16384);

    static string? NearbyManager(Obj? gui)
    {
        string adb = Str(gui, "adb");
        return Path.IsPathFullyQualified(adb) && Regex.IsMatch(adb, @"\A[A-Za-z]:[\\/]")
            ? EmulatorWindows.AdjacentManager(Path.GetDirectoryName(adb)!) : null;
    }

    static IEmulatorProvider Provider(Obj p, Obj? gui)
    {
        foreach (var key in new[] { "provider", "manager", "client" })
            if (p.ContainsKey(key) && Str(p,key).Length == 0)
                throw new EmulatorError("INVALID_TARGET", "设备选项必须为非空字符串");
        if ((p.ContainsKey("index") && Int(p, "index", -1) is < 0 or > 999999)
            || (p.ContainsKey("client") && !EmulatorGames.ContainsKey(Str(p, "client"))))
            throw new EmulatorError("INVALID_TARGET", "实例索引或区服无效");
        bool target = p.ContainsKey("index") || p.ContainsKey("manager");
        string provider = Str(p, "provider", "mumu");
        if (provider is not ("mumu" or "adb"))
            throw new EmulatorError("UNSUPPORTED_PROVIDER", "该模拟器暂无自动管理支持");
        if (gui is not null && Str(gui,"connection","adb") != "adb")
            throw new EmulatorError("UNSUPPORTED_PROVIDER", "请保留 MAA 当前非安卓连接");
        var pin = !target && provider == "mumu" ? DevicePin(gui) : null;
        string? near = NearbyManager(gui);
        if (provider == "adb" || (!target && pin == null && !p.ContainsKey("provider") && near == null &&
            Str(gui,"address") != "" && Str(gui,"adb") != "" && !Flag(gui?["mumu_capture"],"preset_active")))
        {
            if (target || near != null || gui == null || Str(gui,"address") == "" || Str(gui,"adb") == "")
                throw new EmulatorError("INVALID_TARGET", "仅可复用已有明确的非 MuMu ADB 连接");
            return new GenericAdbProvider(p, gui);
        }
        string manager = Str(p,"manager", Str(pin,"manager",near ?? ""));
        if (manager == "")
        {
            var paths = EmulatorWindows.Managers();
            if (paths.Length == 0) throw new EmulatorError("MUMU_NOT_FOUND", "未找到 MuMu 官方管理器");
            if (paths.Length > 1) throw new EmulatorError("MANAGER_SELECTION_REQUIRED", "发现多个 MuMu 安装，请选择一个管理器");
            manager = paths[0];
        }
        return MuMuProvider.Open(manager, p, gui, pin);
    }

    static Obj Emulators(Obj p) => EmulatorResult(() =>
    {
        if (p.Any(kv => kv.Key is not ("provider" or "manager" or "index" or "client")))
            throw new EmulatorError("INVALID_TARGET", "只读查询不接受控制命令");
        if (!p.ContainsKey("manager") && Str(p,"provider","mumu") == "mumu")
        {
            var paths = EmulatorWindows.Managers();
            if (paths.Length > 1)
            {
                var selection = EmulatorFailure("MANAGER_SELECTION_REQUIRED", "发现多个 MuMu 安装，请选择一个管理器");
                selection["managers"] = JsonSerializer.SerializeToNode(paths);
                return selection;
            }
        }
        return Provider(p, null).Inventory();
    });

    static Obj PrepareEmulator(Obj p, Obj? gui, bool launch, bool openGame, Action? cancel = null) =>
        EmulatorResult(() =>
        {
            if (openGame && !launch) throw new EmulatorError("INVALID_TARGET", "只读检查不能启动游戏");
            if (launch && gui != null && !Flag(gui,"idle"))
                throw new EmulatorError("GUI_BUSY", "MAA 正在执行任务，未更改设备");
            return Provider(p,gui).Prepare(launch, openGame, cancel);
        });

    // The caller verifies the official source, APK identity and digest. This is
    // not a public sideload command and will never accept a new device selector.
    static Obj InstallGame(Obj device, string apk) => EmulatorResult(() =>
    {
        if (!Flag(device,"ok") || Str(device,"provider") != "mumu" || Str(device,"game") != "missing" ||
            !EmulatorGames.TryGetValue(Str(device,"client"), out var package) || Str(device,"package") != package ||
            !Path.GetExtension(apk).Equals(".apk", StringComparison.OrdinalIgnoreCase) || !EmulatorWindows.LocalFile(apk))
            throw new EmulatorError("INVALID_INSTALL", "缺少已核验的 APK 或明确的 MuMu 目标");
        using var handle = new FileStream(apk, FileMode.Open, FileAccess.Read, FileShare.Read);
        return MuMuProvider.Open(Str(device,"manager"), device, null, device).Install(device, apk);
    });

    static bool AdbReady(string adb, string address)
    {
        foreach (var line in AdbRun(adb, "devices").Split('\n'))
        {
            var parts = line.Split('\t');
            if (parts.Length != 2 || parts[0] != address) continue;
            if (parts[1].Trim() == "unauthorized") throw new EmulatorError("ADB_UNAUTHORIZED", "请在指定设备上核实调试授权");
            return parts[1].Trim() == "device" && AdbRun(adb, "-s",address,"shell","getprop","sys.boot_completed") == "1";
        }
        return false;
    }

    static HashSet<string> AndroidClients(string adb, string address)
    {
        // Use package membership, never substring matching (Bilibili shares the Official prefix).
        var raw = AdbRun(adb, "-s", address, "shell", "pm", "list", "packages");
        var rows = raw.Split(['\r','\n'], StringSplitOptions.RemoveEmptyEntries);
        if (rows.Length == 0 || rows.Any(line => !line.StartsWith("package:", StringComparison.Ordinal)))
            throw new EmulatorError("PACKAGES_UNKNOWN", "安卓应用列表尚未就绪");
        var installed = rows.Select(line => line[8..].Trim()).ToHashSet(StringComparer.Ordinal);
        return EmulatorGames.Where(kv => installed.Contains(kv.Value)).Select(kv => kv.Key).ToHashSet();
    }

    static Obj SetGame(Obj device, string client, HashSet<string> installed)
    {
        if (client.Length == 0 && installed.Count == 1) client = installed.Single();
        if (!EmulatorGames.TryGetValue(client, out var package))
        {
            var choice = EmulatorFailure("CLIENT_REQUIRED", "无法唯一确定区服，请选择对应的游戏客户端");
            choice["clients"] = JsonSerializer.SerializeToNode(installed.Count == 0 ? EmulatorGames.Keys.Order() : installed.Order());
            choice["index"] = device["index"]?.DeepClone();
            return choice;
        }
        bool present = installed.Contains(client);
        device["client"] = client;
        device["package"] = package;
        device["game"] = present ? "installed" : "missing";
        device["code"] = present ? "READY" : "GAME_MISSING";
        device["state"] = "ready";
        device["ok"] = true;
        return device;
    }

    sealed class GenericAdbProvider(Obj p, Obj gui) : IEmulatorProvider
    {
        public Obj Inventory() => new() { ["ok"] = true, ["provider"] = "adb", ["state"] = "configured" };

        public Obj Prepare(bool launch, bool openGame, Action? cancel)
        {
            cancel?.Invoke();
            string adb = FindAdb(gui) ?? throw new EmulatorError("ADB_NOT_READY", "已有 MAA ADB 路径不可用");
            string address = Str(gui,"address");
            if (!EmulatorWindows.Trusted(adb, true) || !Regex.IsMatch(address, @"\A127\.0\.0\.1:[1-9]\d{0,4}\z") ||
                !ushort.TryParse(address.Split(':')[1], out _))
                throw new EmulatorError("ADB_UNVERIFIED", "仅支持已配置、可核验的本机安卓连接");
            if (!AdbReady(adb, address) && launch) AdbRun(adb, "connect", address);
            if (!AdbReady(adb, address)) throw new EmulatorError("ADB_NOT_READY", "请启动已有模拟器");
            var ready = SetGame(new Obj { ["provider"]="adb", ["address"]=address, ["adb"]=adb },
                Str(p,"client", Str(gui,"client")), AndroidClients(adb, address));
            if (openGame && Str(ready,"game") == "installed")
            {
                var pkg = Str(ready, "package");
                if (AdbRun(adb, "-s", address, "shell", "pidof", pkg).Length == 0)
                    throw new EmulatorError("MANUAL_START_REQUIRED", "请在现有模拟器中打开对应游戏");
            }
            return ready;
        }
    }
}
