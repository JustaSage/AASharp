// SPDX-License-Identifier: CC0-1.0
using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        static string TemporaryHelper(string token) =>
            Path.Combine(Path.GetTempPath(), "AASharp-uninstall-" + token + ".exe");
        string Ticket(string token) => Path.Combine(root,"remove-" + token + ".json");

        static bool DesktopRunning()
        {
            if (!Mutex.TryOpenExisting(DesktopMutexName,out var mutex)) return false;
            mutex.Dispose();
            return true;
        }

        static IEnumerable<string> OwnedList(Obj record,string name) =>
            (record[name] as Arr ?? new Arr()).Select(n=>n!.GetValue<string>()).Distinct(StringComparer.OrdinalIgnoreCase);

        Obj QueueRemoval(Obj active,bool quiet)
        {
            using var owner=Process.GetCurrentProcess();
            string token=Guid.NewGuid().ToString("N"), temp=TemporaryHelper(token);
            Require(IsRegularLocal(temp), "临时目录无法核验");
            File.Copy(Self,temp,false);
            try
            {
                string hash=BinaryHash(temp);
                Require(hash==Str(active,"sha256"),"正在运行的安装程序与登记版本不符");
                Atomic(Ticket(token),new Obj { ["pid"]=owner.Id, ["started"]=owner.StartTime.ToUniversalTime().Ticks,
                    ["sha256"]=hash, ["pointer"]=BinaryHash(Pointer), ["created"]=DateTimeOffset.UtcNow.ToUnixTimeSeconds() });
                var start=new ProcessStartInfo(temp) { UseShellExecute=false, CreateNoWindow=true,
                    WorkingDirectory=Path.GetDirectoryName(temp)! };
                start.ArgumentList.Add("_finish-uninstall");
                start.ArgumentList.Add(token);
                using var worker=Process.Start(start) ?? throw new IOException("无法启动卸载助手");
                return new Obj { ["ok"]=true, ["state"]="uninstall_pending", ["code"]="OK", ["quiet"]=quiet,
                    ["message"]="将在退出后移除 AA# 和随附的 MAA，保留个人数据及独立安装的 MAA。" };
            }
            catch
            {
                if (File.Exists(Ticket(token))) File.Delete(Ticket(token));
                if (File.Exists(temp)) File.Delete(temp);
                throw;
            }
        }

        public int Finish(string token)
        {
            if (hive == null || !Regex.IsMatch(token,@"\A[a-f0-9]{32}\z") ||
                !SamePath(Self,TemporaryHelper(token))) return 2;
            string ticket=Ticket(token);
            if (!IsRegularLocal(ticket) || !IsRegularLocal(Self) || !File.Exists(ticket)) return 2;
            var request=ReadObject(ticket,4096);
            if (request==null || DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (request["created"]?.GetValue<long>() ?? 0) is < 0 or > 90
                || BinaryHash(Self)!=Str(request,"sha256")) return 2;
            try
            {
                using var parent=Process.GetProcessById(Int(request,"pid"));
                if (parent.StartTime.ToUniversalTime().Ticks != request["started"]?.GetValue<long>() ||
                    !parent.WaitForExit(30000)) return 2;
            }
            catch (ArgumentException) { /* The matching image already exited. */ }
            try
            {
                var result=Uninstall(new Obj { ["quiet"]=true }, request);
                return Flag(result,"ok") ? 0 : 1;
            }
            finally
            {
                if (File.Exists(ticket)) File.Delete(ticket);
                EmptyFolder(root);
                // The running temporary helper belongs to the Windows temp folder.
                // Never schedule a privileged cleanup or install a persistent task.
            }
        }

        // Preserve receipts and screenshots without letting the next installation
        // resume a previous setup or use stale emulator bindings.
        bool ArchiveState()
        {
            if (stateDirectory==null || !Directory.Exists(stateDirectory)) return true;
            try
            {
                var saved=Path.Combine(root,"backups","state-"+Guid.NewGuid().ToString("N"));
                if (!IsRegularLocal(saved) || !IsRegularLocal(stateDirectory) ||
                    !SamePath(Path.GetFileName(stateDirectory),"state") ||
                    !SamePath(Path.GetFileName(Path.GetDirectoryName(stateDirectory)!)!,"AASharp")) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(saved)!);
                Directory.Move(stateDirectory,saved);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        public Obj Uninstall(Obj p,Obj? request=null)
        {
            if (p.Any(kv=>kv.Key!="quiet" || kv.Value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)))
                return InstallFailure("INVALID_ARGUMENT","卸载只接受 quiet 参数");
            if (!File.Exists(Pointer)) return InstallFailure("NOT_INSTALLED","未找到当前用户的 AA# 安装记录");
            if (hive != null && DesktopRunning()) return InstallFailure("DESKTOP_RUNNING","请先退出 AA# 桌面助手");
            var preserved=new Arr();
            using (var guard=Lock())
            using (var gate=Enter())
            {
                if (Active()) return InstallFailure("BUSY","工作流尚未结束，未移除任何组件");
                var active=CurrentInstall();
                if (active==null || (request!=null && (Str(request,"sha256")!=Str(active,"sha256") ||
                    Str(request,"pointer")!=BinaryHash(Pointer))))
                    return InstallFailure("TARGET_CHANGED","安装状态已变化，已停止卸载");
                string[] versions=OwnedList(active,"versions").ToArray();
                string[] hosts=OwnedList(active,"hosts").ToArray();
                Require(versions.Contains(Str(active,"sha256")) && versions.All(hash=>Regex.IsMatch(hash,@"\A[a-f0-9]{64}\z")),
                    "版本记录损坏，未删除任何文件");
                if (hive != null)
                {
                    using var entry=hive.OpenSubKey(UninstallKey);
                    Require(entry==null || OwnedEntry(entry,AppValues(active)), "卸载信息与登记版本不符，未删除文件");
                    if (request==null && (SamePath(Self,Str(active,"path")) || (Flag(active,"legacy_command") && SamePath(Self,LegacyCommand))))
                        return QueueRemoval(active,Flag(p,"quiet"));
                }
                // Test exclusive access before removing entry points. Never terminate another process.
                foreach (string hash in versions)
                {
                    string path=VersionPath(hash);
                    if (!File.Exists(path) || !IsRegularLocal(path) || BinaryHash(path)!=hash) continue;
                    try { using var handle=File.Open(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None); }
                    catch (IOException) { return InstallFailure("BINARY_BUSY","AA# 仍在使用，请关闭活动客户端"); }
                }
                using var claim=ClaimPrivateMaa(root);
                if (claim==null)
                    return InstallFailure("MAA_INSTALL_BUSY","AA# 正在准备 MAA，请稍后再卸载");
                if (!RemovePrivateMaa(root,Str(active["previous"],"bridge_sha256"))) preserved.Add("private_maa");
                if (!MaaCache.Remove(root)) preserved.Add("maa_download");
                if (hive != null)
                {
                    if (Flag(active,"legacy_command") && File.Exists(LegacyCommand))
                    {
                        if (IsRegularLocal(LegacyCommand) && BinaryHash(LegacyCommand)==Str(active,"sha256"))
                            File.Delete(LegacyCommand);
                        else preserved.Add("modified_command");
                    }
                    if (Flag(active,"terminal_owned"))
                    {
                        if (PlanPath(active,null) is { } edit && WritePath(edit.Before,edit.After)) NotifyPath();
                        else preserved.Add("modified_path");
                    }
                    SwitchRun(active,null);
                    if (File.Exists(Shortcut))
                    {
                        if (IsRegularLocal(Shortcut) && BinaryHash(Shortcut)==Str(active,"shortcut_sha256")) File.Delete(Shortcut);
                        else preserved.Add("shortcut");
                    }
                    RemoveRegistration(active);
                }
                foreach (string host in hosts)
                {
                    if (CheckHost(host)=="matched") RemoveHost(host);
                    else if (Directory.Exists(host)) preserved.Add("modified_skill");
                }
                foreach (string hash in versions)
                {
                    string path=VersionPath(hash);
                    if (!File.Exists(path)) continue;
                    if (!IsRegularLocal(path) || BinaryHash(path)!=hash) { preserved.Add("modified_binary"); continue; }
                    File.Delete(path);
                    EmptyFolder(Path.GetDirectoryName(path)!);
                }
                EmptyFolder(Path.Combine(root,"versions"));
                File.Delete(Pointer);
            }
            if (!ArchiveState()) preserved.Add("state");
            string gateFile=Path.Combine(root,"install.lock");
            if (IsRegularLocal(gateFile) && File.Exists(gateFile) && new FileInfo(gateFile).Length==0) File.Delete(gateFile);
            EmptyFolder(root);
            return new Obj { ["ok"]=true, ["state"]="uninstalled", ["code"]="OK", ["preserved"]=preserved,
                ["message"]=preserved.Any(item=>item?.ToString()=="private_maa")
                    ? "已卸载 AA#。MAA 文件被占用或无法核验，已保留。"
                    : "已卸载 AA# 并清理随附的 MAA，保留个人数据及独立安装的 MAA。" };
        }
    }
}
