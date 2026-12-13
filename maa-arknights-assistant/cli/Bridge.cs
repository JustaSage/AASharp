using System.Reflection;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    static readonly string Home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
#if FLOW_FIXTURE || AASHARP_FIXTURE
    const bool FixtureBuild=true;
    static readonly string Dir=Path.GetFullPath(Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR")
        ?? throw new InvalidOperationException("An isolated test mailbox is required."));
#else
    const bool FixtureBuild=false;
    static readonly string Dir=PrivateStateDirectory();
    static string PrivateStateDirectory()
    {
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AASharp","state");
        Require(IsRegularLocal(path),"AA# 工作目录必须是本地独立目录");
        return path;
    }
#endif
    static readonly string Job = Path.Combine(Dir,"workflow.json");
    static string BuildVersion => typeof(Cli).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

    static Stream Resource(string name) => typeof(Cli).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidOperationException("AA# 缺少内嵌资源 " + name);
    static string ResourceText(string name)
    {
        using var reader = new StreamReader(Resource(name));
        return reader.ReadToEnd();
    }
    static void PrintLicenses()
    {
        const string repository = "https://github.com/JustaSage/AASharp";
        Console.WriteLine($"AA# {BuildVersion} | Windows single-file distribution | AGPL-3.0-only");
        Console.WriteLine("Use aa# examples --export for the separately reusable CC0 source examples.");
        string revision = BuildVersion.Split('+').Last();
        if (Regex.IsMatch(revision, @"\A[0-9a-f]{40}\z"))
        {
            Console.WriteLine($"Corresponding source: {repository}/archive/{revision}.zip");
            Console.WriteLine($"Build instructions: {repository}/blob/{revision}/BUILDING.md");
            Console.WriteLine($"License scope: {repository}/blob/{revision}/maa-arknights-assistant/references/licensing.md");
            Console.WriteLine($"File inventory: {repository}/blob/{revision}/REUSE.toml");
        }
        else Console.WriteLine($"Project repository: {repository} (local build without commit metadata)");
        Console.WriteLine(ResourceText("licensing.md"));
        foreach (var name in typeof(Cli).Assembly.GetManifestResourceNames().Where(x=>x.StartsWith("notices/")).Order())
        {
            Console.WriteLine($"\n--- {name} ---");
            Console.WriteLine(ResourceText(name));
        }
    }

    static Obj BundleInfo()
    {
        using var bridge=Resource("MaaGuiBridge.dll");
        var hash=Convert.ToHexStringLower(SHA256.HashData(bridge));
        var manuals=typeof(Cli).Assembly.GetManifestResourceNames().Count(n=>n.StartsWith("manual/"));
        Require(bridge.Length>0 && manuals>0 && ResourceText("AccountsVision.ps1").Length>0
            && ResourceText("notices/CC0-1.0.txt").Length>0 && ResourceText("notices/MAA-AGPL-3.0.txt").Length>0
            && ResourceText("notices/dotnet-LICENSE.txt").Length>0 && ResourceText("notices/dotnet-WindowsDesktop-LICENSE.txt").Length>0
            && ResourceText("MaaAccountLayout.json").Length>0 && MaaUpgrade.Value.Program.Count>0
            && ResourceText("notices/dotnet-THIRD-PARTY-NOTICES.txt").Length>0 && Docs("账号切换")["hits"] is Arr { Count:>0 },
            "AA# 内嵌资源自检失败");
        return new() { ["ok"]=true, ["version"]=BuildVersion, ["runtime"]="dotnet-single-file", ["fixture"]=FixtureBuild, ["actions"]=Actions.Length,
            ["manual_files"]=manuals, ["bridge_sha256"]=hash, ["architecture"]=System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString() };
    }

    // DOTNET_STARTUP_HOOKS requires a path on disk. Existing cached bytes must
    // match the payload from this very executable before another process loads it.
    static string BridgeFile()
    {
        using var stream = Resource("MaaGuiBridge.dll");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var data = buffer.ToArray();
        string hash = Convert.ToHexStringLower(SHA256.HashData(data));
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AASharp","bridge",hash);
        Require(IsRegularLocal(folder) && !folder.Contains(';'), "桥接缓存目录无效");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "MaaGuiBridge.dll");
        if (!File.Exists(path))
        {
            string temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                using (var f = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) f.Write(data);
                try { File.Move(temp,path); } catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(temp); }
        }
        var file = new FileInfo(path);
        Require(!file.Attributes.HasFlag(FileAttributes.ReparsePoint) && file.Length == data.Length
            && File.ReadAllBytes(path).AsSpan().SequenceEqual(data), "桥接 DLL 校验失败，未启动 MAA");
        return path;
    }

    static IDisposable Lock() => FileLock(Path.Combine(Dir,"workflow.lock"));
    static IDisposable FileLock(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var f = new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.ReadWrite);
        try
        {
            for (int i=0;;i++)
            {
                try { f.Lock(0,1); return f; }
                catch (IOException e) when ((e.HResult & 0xffff) == 33 && i<100) { Thread.Sleep(100); }
            }
        }
        catch { f.Dispose(); throw; }
    }

    static void Atomic(string path, JsonNode value)
    {
        var folder=Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try
        {
            using (var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                f.Write(Encoding.UTF8.GetBytes(Json(value)));
            for (int i=0;;i++)
            {
                try { File.Move(temp,path,true); return; }
                catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) &&
                    (ex.HResult & 0xffff) is 5 or 32 or 33 && i<7) { Thread.Sleep(Math.Min(10<<i,100)); }
            }
        }
        finally { File.Delete(temp); }
    }

    static Obj? Read(string path) => ReadObject(path,32*1024*1024);
    static Obj? ReadObject(string path,int max)
    {
        try
        {
            using var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
            Require(file.Length<=max,"本地回执过大");
            using var reader = new StreamReader(file, new UTF8Encoding(false,true));
            return JsonNode.Parse(reader.ReadToEnd(), documentOptions:new() { AllowDuplicateProperties=false }) as Obj
                ?? throw new InvalidOperationException("无效的本地记录");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }
    static Obj Current() => ReadWorkflow(Thread.Sleep);
    static Obj ReadWorkflow(Action<int> wait)
    {
        // Retry only this file on a sharing or byte-range lock conflict. A
        // disappearing record after contention is not evidence of an idle GUI.
        IOException? blocked=null;
        for (int attempt=0;;attempt++)
        {
            Obj? job;
            try { job=Read(Job); }
            catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && attempt<4)
            {
                blocked=ex;
                wait(10<<attempt);
                continue;
            }
            if (job!=null)
            {
                var state=Str(job,"state");
                Require(ActiveStates.Contains(state) || state is "idle" or "completed" or "failed" or "stopped" or "needs_attention",
                    "工作流记录无效或来自不兼容的版本");
                return job;
            }
            if (blocked!=null) throw new IOException("任务记录已变化，请重新查看任务状态。",blocked);
            return new Obj { ["state"]="idle" };
        }
    }

    static bool Active() => ActiveStates.Contains(Str(Current(),"state"));
    static string StopPath(Obj job)
    {
        string id = Str(job,"id");
        Require(Regex.IsMatch(id,@"\A[a-f0-9]{32}\z"),"无效任务 ID");
        return Path.Combine(Dir,"cancel-"+id);
    }
    static Arr Identity(Obj gui) => new(new[] {"platform","pid","profile","client","connection","address"}
        .Select(k=>gui[k]?.DeepClone()).ToArray());
    static bool Same(Obj a,Obj b) => JsonNode.DeepEquals(Identity(a),Identity(b));

    static Obj Rpc(string action, Obj? args=null, double timeout=8)
    {
        string key = Guid.NewGuid().ToString("N");
        var req=Path.Combine(Dir,"request-"+key+".json");
        var res=Path.Combine(Dir,"response-"+key+".json");
        var payload=args?.DeepClone().AsObject() ?? new Obj();
        payload["id"]=key;
        payload["action"]=action;
        double until=Now()+timeout;
        payload["expires"]=until;
        Require(Encoding.UTF8.GetByteCount(Json(payload))<=131072,"桥接请求过长");
#if MAA_HOST
        if (InMaaHost && action is not ("switch_profile" or "shutdown")) return OnHost(payload,action,key,until);
#endif
        Atomic(req,payload);
        Exception? denied=null;
        try
        {
            while (Now()<until)
            {
                Obj? reply;
                try
                {
                    reply=ReadObject(res,action=="capture_frame" ? 22377816 : 32*1024*1024);
                    denied=null;
                }
                catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && (e.HResult & 0xffff) is 5 or 32 or 33)
                { denied=e; Thread.Sleep(50); continue; }
                if (reply==null) { Thread.Sleep(100); continue; }
                Require(Flag(reply,"ok"),Str(reply,"error","GUI 拒绝请求"));
                if (action is "capture_frame" or "start" or "switch_profile" or "shutdown" or "bind_connection")
                    Require(Str(reply,"id")==key,"GUI 操作回执 ID 不匹配");
                if (action=="capture_frame" && Now()>=until) throw new TimeoutException("MAA 引擎截图已过期");
                return reply;
            }
            throw denied ?? new TimeoutException("GUI 桥接无响应，请核对桌面版是否已从桥接入口启动，勿重复提交。");
        }
        finally
        {
            // A consumer or a host trash filter can have moved the file already.
            // Never mask the first error or turn a received start into a retry.
            foreach (string file in new[]{req,res})
                try { if (File.Exists(file)) File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    static bool IsPrivateProcess(Process process,string exe)=>MatchMaaImage(process,exe)==true;

    static bool? MatchMaaImage(Process process,string exe)
    {
        try
        {
            using var self=Process.GetCurrentProcess();
            if (process.SessionId!=self.SessionId) return false;
            return process.MainModule?.FileName is {Length:>0} image
                ? string.Equals(image,exe,StringComparison.OrdinalIgnoreCase) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception
                                  or NotSupportedException or ArgumentException) { return null; }
    }

    static Obj VerifiedApp(Obj gui,string? exe)
    {
        var folder=Str(gui,"maa_dir");
        Require(exe!=null && Str(gui,"platform")=="windows" && Path.IsPathFullyQualified(folder)
            && string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                Path.GetDirectoryName(exe),StringComparison.OrdinalIgnoreCase),
            "当前桥接不属于 AA# 安装的 MAA，已停止");
#if !FLOW_FIXTURE && !AASHARP_FIXTURE
        using var process=Process.GetProcessById(Int(gui,"pid"));
        Require(IsPrivateProcess(process,exe!),"MAA 进程与安装目录不符，已停止");
#endif
        return gui;
    }
    static Obj Connected(bool launch=false,bool skipAutoRun=true,bool withTimers=false,bool activityOnly=false,bool profileNamesOnly=false)
    {
        var exe=AppPath() ?? throw new InvalidOperationException("尚未安装 AA# 安装的 MAA，请运行 aa# setup");
        Obj? fields=profileNamesOnly ? new Obj {["profile_names_only"]=true} :
            activityOnly ? new Obj {["activity_only"]=true} : withTimers ? new Obj {["with_timers"]=true} : null;
        Obj Status(double timeout) => VerifiedApp(Rpc("status",fields,timeout),exe);
#if MAA_HOST
        if (InMaaHost) return Status(3);
#endif
        try { return Status(2); }
        catch (TimeoutException) when (launch) { }
        using var guard=FileLock(Path.Combine(Dir,"launch.lock"));
        Require(exe==AppPath(),"启动时 MAA 发生变化");
        try { return Status(1); }
        catch (TimeoutException) { }
        Require(Path.IsPathFullyQualified(exe) && Path.GetFileName(exe).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase)
            && File.Exists(exe) && File.Exists(Path.ChangeExtension(exe,"dll")), "AA# 安装的 MAA 组件不完整");
        foreach (var proc in Process.GetProcessesByName("MAA"))
        using (proc)
        {
            if (!IsPrivateProcess(proc,exe)) continue;
            // MAA can already be starting from Explorer, logon or scheduled wake.
            // Wait for that exact process instead of opening another window.
            for (int n=0;n<10 && !proc.HasExited && DateTime.Now-proc.StartTime<TimeSpan.FromSeconds(40);n++)
            {
                try
                {
                    var ready=Status(2);
                    Require(Int(ready,"pid")==proc.Id,"MAA 正在重启，请重新核对进程");
                    return ready;
                }
                catch (TimeoutException) { }
            }
            throw new InvalidOperationException("MAA 正在启动或未响应，未重复启动");
        }
        var psi=new ProcessStartInfo(exe){ UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(exe)! };
        if (skipAutoRun) psi.ArgumentList.Add("--skip-startup-auto-run");
        bool autoLoad=false;
#if !FLOW_FIXTURE && !MAA_HOST
        if (string.Equals(exe,PrivateMaaExe,StringComparison.OrdinalIgnoreCase))
        {
            string folder=Path.GetDirectoryName(exe)!;
            using var gate=FileLock(Path.Combine(Path.GetDirectoryName(folder)!,"install.lock"));
            string digest=InstalledDigest(folder);
            if (digest.Length>0)
            {
                Require(PrivateAppPath(folder)!=null,"MAA 安装目录发生变化");
                using var repair=ChangeRuntime(folder,folder,digest);
                repair?.Commit();
                autoLoad=true;
            }
            else Require(PackageRuntime(folder,folder).Digest=="","请通过当前的 AA# 安装程序恢复连接");
        }
#endif
        string[] oldLaunchVariables=[
            "MAA_GUI_BRIDGE","MAA_OLD_HOOKS","AASHARP_HOST_EXE","AASHARP_HOST_SHA256",
            "MAA_SKILL_APP_PATH","MAA_PROFILE_RESTART","AASHARP_CONTROL_DISABLED","AASHARP_PROFILE_HANDOFF",
#if !AASHARP_FIXTURE
            "MAA_BRIDGE_DIR","MAA_GUI_EXE",
#endif
        ];
        if (autoLoad)
        {
            // A registered MAA starts just like a double-click. Windows PowerShell
            // can inherit additional copies of an outer caller's pipes, beyond
            // stdin/out/err. Leave all those handles with the caller.
            // Only discard legacy launch hints in this CLI process.
            foreach (var name in oldLaunchVariables)
                if (Environment.GetEnvironmentVariable(name)!=null)
                    Environment.SetEnvironmentVariable(name,null,EnvironmentVariableTarget.Process);
            psi.UseShellExecute=true;
        }
        else
        {
            foreach (var name in oldLaunchVariables) psi.Environment.Remove(name);
            string hooks=Environment.GetEnvironmentVariable("DOTNET_STARTUP_HOOKS") ?? "";
            psi.Environment["MAA_GUI_BRIDGE"]="1";
            psi.Environment["MAA_BRIDGE_DIR"]=Dir;
            psi.Environment["AASHARP_HOST_EXE"]=Self;
            psi.Environment["AASHARP_HOST_SHA256"]=BinaryHash(Self);
            psi.Environment["MAA_OLD_HOOKS"]=hooks;
            psi.Environment["DOTNET_STARTUP_HOOKS"]=BridgeFile()+(hooks.Length==0 ? "" : ";"+hooks);
        }
        using var started=Process.Start(psi) ?? throw new InvalidOperationException("无法启动 MAA");
        for (int i=0;i<12;i++)
        {
            try { return Status(2); }
            catch (TimeoutException) { Thread.Sleep(500); }
        }
        throw new TimeoutException("GUI 未连接，请检查启动弹窗");
    }
}
