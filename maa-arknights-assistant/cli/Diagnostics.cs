using System.Security.Cryptography;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AASharp;

internal static partial class Cli
{
    const int DiagnosticTailLimit = 2 * 1024 * 1024;
    const string CaptureGuide = "MuMu 12 开启应用保活时，核对同一实例的 MuMu 截图增强、安装目录和 MuMu 触控增强。截图选中 MumuExtras、触控模式 MumuExtras、输入 ready 和实际游戏画面应分别验证。deferred 表示等待游戏渲染。MuMuManager 的 6.x 版本号不能用来判断是旧版 MuMu 6。";
    static Arr CaptureSources() => new(
        "https://docs.maa.plus/zh-cn/manual/connection.html#mumu-截图增强模式",
        "https://github.com/MaaAssistantArknights/MaaAssistantArknights/blob/v6.23.3/src/MaaWpfGui/Main/AsstProxy.cs#L1178-L1194");

    static bool DiagnosticReadError(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or JsonException
            or InvalidOperationException or NotSupportedException or OverflowException;
    static string DiagnosticHash(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    static FileStream OpenDiagnosticLog(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // Match an open file rather than a path so rotation cannot replay an old log.
    [StructLayout(LayoutKind.Sequential)]
    struct LogFileInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out LogFileInfo info);

    static string LogFileId(FileStream stream)
    {
        if (!GetFileInformationByHandle(stream.SafeFileHandle, out var info))
            throw new IOException("读取日志文件标识失败");
        return $"{info.Volume:x8}-{info.IndexHigh:x8}{info.IndexLow:x8}";
    }

    static string LogAnchor(FileStream stream, long end, int count = 96)
    {
        var size = (int)Math.Min(end, count);
        Span<byte> bytes = stackalloc byte[size];
        stream.Position = end - size;
        stream.ReadExactly(bytes);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    static string? DiagnosticFolder(Obj gui)
    {
        string folder = Str(gui, "maa_dir");
        return Str(gui, "platform") == "windows" && Path.IsPathFullyQualified(folder)
            ? Path.Combine(folder, "debug") : null;
    }

    static string[] TailLines(string path, int limit)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return [];
        using var stream = OpenDiagnosticLog(path);
        int length = (int)Math.Min(limit, stream.Length);
        long offset = stream.Length - length;
        stream.Position = offset;
        var bytes = new byte[length];
        stream.ReadExactly(bytes);
        var text = Encoding.UTF8.GetString(bytes);
        if (offset > 0) text = text.IndexOf('\n') is int first && first >= 0 ? text[(first + 1)..] : "";
        return text.Split('\n');
    }

    static Obj Diagnosis(Obj s, double? since = null)
    {
        string? folder = DiagnosticFolder(s);
        if (folder is null) return BasicDiagnosis(s);
        var files = new Arr();
        var logs = new Arr();
        var relevant = new Regex("ERR|WARN|WRN|TaskChainError|ConnectFailed|Connection refused|Failed to connect|offline|连接失败|连接成功|失败|错误",
                                 RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (string name in new[] { "gui.log", "asst.log" })
        {
            var path = Path.Combine(folder, name);
            try
            {
                if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)
                    || (File.GetLastWriteTimeUtc(path) - DateTime.UnixEpoch).TotalSeconds < (since ?? Now() - 300)) continue;
                foreach (var line in TailLines(path, 65536).Where(x => relevant.IsMatch(x)).TakeLast(16))
                    logs.Add(line.TrimEnd('\r'));
                files.Add(name);
            }
            catch (Exception e) when (DiagnosticReadError(e)) { }
        }
        if (s["logs"] is Arr guiLogs)
            foreach (var line in guiLogs.TakeLast(30)) logs.Add(line?.DeepClone());
        var combined = (Obj)s.DeepClone();
        combined["logs"] = logs;
        var result = BasicDiagnosis(combined);
        var capture = CaptureDiagnostic(s);
        result["capture"] = capture;
        if (capture.ContainsKey("manager_version") || Str(capture["settings"], "connection_preset") == "MuMuEmulator12" ||
            (result["diagnoses"] as Arr)?.Any(d => Str(d, "code") is "account" or "screenshot" or "touch") == true)
            result["capture_help"] = new Obj { ["findings"] = CaptureFindings(capture), ["advice"] = CaptureGuide, ["sources"] = CaptureSources() };
        result["recent_files"] = files;
        return result;
    }

    static Obj CaptureTest()
    {
        using var lease = Lock();
        Require(!Active(), "多步任务执行中，不能测试截图");
        var gui = Connected();
        Require(Str(gui, "platform") == "windows" && Flag(gui, "idle"), "截图测试需要空闲的 Windows MAA");
        Require(Int(gui, "pid") > 0 && Str(gui, "address").Length > 0, "无法核对目标进程或设备");
        return Rpc("capture_test", new Obj { ["pid"] = Int(gui, "pid"), ["address"] = Str(gui, "address") }, 90);
    }

    static Obj Repair(Obj s)
    {
        using var lease = Lock();
        Require(!Active() && Flag(s, "idle"), "请先核对进行中的操作");
        var current = VerifiedApp(Rpc("status"), AppPath());
        Require(Same(current, s) && Flag(current, "idle"), "修复前目标发生变化");
        var resolved = ResolveDevice(current);
        var (_, address) = Emulator(resolved);
        var after = VerifiedApp(Rpc("status"), AppPath());
        Require(Same(after, resolved), "修复后目标发生变化");
        return new Obj { ["ok"] = true, ["ready_address"] = address, ["replayed"] = false, ["gui"] = Present(after) };
    }

    static Obj Updates()
    {
        var shared = AppPath();
        Obj gui;
        try { gui = VerifiedApp(Rpc("status", timeout: 2), shared); }
        catch (TimeoutException) when (shared is not null)
        {
            gui = new Obj { ["platform"] = "windows", ["maa_dir"] = Path.GetDirectoryName(shared) };
        }
        var result=new Obj { ["ok"] = true, ["updates"] = CheckUpdates(gui) };
        if (gui["resource_update"] is Obj live) result["resource_update"]=live.DeepClone();
        return result;
    }
}
