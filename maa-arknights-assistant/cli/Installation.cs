// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;
using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    static string LocalPrograms => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    static NativeInstall Distribution => new(Path.Combine(LocalPrograms, "AASharp"), Home,
        Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Programs),notifyEnvironment:true,
        stateDirectory:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AASharp","state"));
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("SingleFile","IL3000",
        Justification="Local upgrades require the empty assembly location of a single-file publish.")]
    static Obj InstallAssistant(Obj p)
    {
        if (Flag(p,"upgrade") && typeof(Cli).Assembly.Location.Length!=0)
            return InstallFailure("INVALID_CANDIDATE","本地升级需要完整发布的 AA# 单文件程序");
        return Distribution.Install(p, Self, BuildVersion);
    }
    static Obj InstalledAssistant(Obj p) => Distribution.Inspect(p);
    static Obj SelfUpdate(Obj p) => Distribution.Update(p);

    static Obj InstallFailure(string code, string message) => new()
    {
        ["ok"] = false, ["state"] = "needs_attention", ["code"] = code,
        ["message"] = message, ["error"] = message, ["retryable"] = false
    };

    static bool IsRegularLocal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) ||
            path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) return false;
        // New paths are fine. Refuse traversal through existing directory junctions and links.
        for (string? item = Path.GetFullPath(path); item != null; item = Path.GetDirectoryName(item))
        {
            try { if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return false; }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { }
        }
        return true;
    }

    static string BinaryHash(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }

    // Only a desktop installation may explicitly opt into user PATH registration.
    sealed partial class NativeInstall(string root, string home, RegistryKey? hive = null, string? startMenu = null,
        bool notifyEnvironment = false, string? stateDirectory = null)
    {
        const string Skill = "maa-arknights-assistant";
        const long MaxBinary = 256 * 1024 * 1024;
        string Pointer => Path.Combine(root, "current.json");
        string VersionPath(string digest) => Path.Combine(root, "versions", digest, "aa#.exe");
        static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        string Host(Obj p)
        {
            if (!p.ContainsKey("host")) return "";
            string value = Str(p, "host");
            string path = value.ToLowerInvariant() switch
            {
                "codex" => Path.Combine(home, ".agents", "skills", Skill),
                "doubao" => Path.Combine(home, "Doubao", "skills", Skill),
                "workbuddy" => Path.Combine(home, ".workbuddy", "skills", Skill),
                _ => value
            };
            Require(Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\",StringComparison.Ordinal)
                && SamePath(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), Skill),
                "host 应为 codex、doubao、workbuddy 或包含 SKILL.md 的 maa-arknights-assistant 绝对目录");
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }

        // Keep this entry static across releases. A user may have edited it.
        // Inspect compares bytes and never silently resets an existing skill.
        static string Guide() => """
            ---
            name: maa-arknights-assistant
            description: 通过本机 AA# 协助安装、验证和操作明日方舟 MAA 桌面版，支持日常、账号轮换、查询与停止。
            ---

            # AA# for Windows

            只使用已授权的 AA# MCP 工具。缺少 MCP 连接时说明需要启用 AA# 接入，等待连接恢复。不要自行探测环境或绕过权限拒绝。

            用 maa_catalog 查看可用操作，maa_docs 查询手册。安装和补齐使用 maa_setup，按返回的状态接续。只读检查用 maa_inventory、maa_verify 和 maa_doctor。安装验收不启动任务，登录由玩家本人完成。

            仅在玩家明确要求任务后才用 maa_plan 预览，再对同一目标调用 maa_start。核对客户端、设备、消费权限和账号范围。仅按明确授权使用药剂、源石或仓库物品。任务中断先查 maa_status 或 maa_wait_event，禁止重复提交。玩家要求停止时用 maa_stop。不要在聊天中展示登录凭据、验证码和个人截图。
            """ + "\n";

        string CheckHost(string host)
        {
            if (host.Length == 0) return "cli_only";
            var folder = new DirectoryInfo(host);
            if (folder.LinkTarget is not null)
            {
                string managed = Path.Combine(home, ".maa-skill", "managed", "repo", Skill);
                var target = folder.ResolveLinkTarget(true);
                return target is not null && SamePath(target.FullName, managed) && File.Exists(Path.Combine(managed,"SKILL.md"))
                    ? "legacy_managed" : "conflict";
            }
            if (!IsRegularLocal(host) || File.Exists(host)) return "conflict";
            if (!folder.Exists) return "missing";
            string file = Path.Combine(host, "SKILL.md");
            return IsRegularLocal(file) && File.Exists(file) && new FileInfo(file).Length <= 16384 &&
                File.ReadAllBytes(file).AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Guide())) ? "matched" : "conflict";
        }

        void AddHost(string host)
        {
            string parent = Path.GetDirectoryName(host)!;
            Directory.CreateDirectory(parent);
            var stage = Directory.CreateDirectory(Path.Combine(parent, ".aa-stage-" + Guid.NewGuid().ToString("N")));
            try
            {
                File.WriteAllText(Path.Combine(stage.FullName, "SKILL.md"), Guide(), new UTF8Encoding(false));
                Require(CheckHost(host) == "missing", "宿主目录已变化，保留原文件");
                Directory.Move(stage.FullName, host);
            }
            finally { if (Directory.Exists(stage.FullName)) Directory.Delete(stage.FullName, true); }
        }

        Obj? CurrentInstall()
        {
            Require(IsRegularLocal(Pointer), "安装记录路径异常");
            if (!File.Exists(Pointer)) return null;
            var record = ReadObject(Pointer, 128 * 1024);
            Require(record != null && Int(record, "schema") == 1 && Valid(record), "安装记录或现有命令无法核实，未替换");
            return record;
        }

        bool Valid(Obj row)
        {
            string hash = Str(row, "sha256");
            if (!Regex.IsMatch(hash, @"\A[a-f0-9]{64}\z") || Str(row,"version").Length == 0) return false;
            string path = VersionPath(hash);
            return SamePath(Str(row, "path"), path) && IsRegularLocal(path) && File.Exists(path)
                && new FileInfo(path).Length is > 0 and <= MaxBinary && BinaryHash(path) == hash;
        }

        Obj Describe(Obj record, string host, string state)
        {
            var result = record.DeepClone().AsObject();
            result.Remove("previous");
            result.Remove("hosts");
            result.Remove("versions");
            result.Remove("shortcut_sha256");
            result["state"] = state;
            result["runtime"] = "dotnet-single-file";
            result["host_state"] = CheckHost(host);
            result["ok"] = Str(result,"host_state") is "matched" or "cli_only" or "legacy_managed";
            result["code"] = Flag(result,"ok") ? "OK" : "HOST_MISMATCH";
            if (host.Length > 0) result["host_link"] = host;
            return result;
        }

        public Obj Inspect(Obj p)
        {
            var record = CurrentInstall();
            return record is null ? InstallFailure("NOT_INSTALLED","当前用户未安装 AA# 单文件版") :
                Describe(record,Host(p),"installed");
        }

        IDisposable Enter()
        {
            string gate = Path.Combine(root, "install.lock");
            Require(IsRegularLocal(gate) && IsRegularLocal(Pointer), "安装位置无效");
            return FileLock(gate);
        }

        public Obj Install(Obj p, string source, string version)
        {
            if (p.ContainsKey("upgrade") && (p.Count!=1 || !Flag(p,"upgrade")))
                return InstallFailure("INVALID_ARGUMENT","本地升级不能同时更改宿主或命令登记");
            string host = Host(p);
            if (CheckHost(host) == "conflict")
                return InstallFailure("HOST_CONFLICT", "目标技能目录已有其他内容，未覆盖。请保留原件并选择其他宿主。");
            Require(Path.GetExtension(source).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                    !SamePath(Path.GetFileName(source),"dotnet.exe") && IsRegularLocal(source) &&
                    new FileInfo(source).Length is > 0 and <= MaxBinary, "请使用已发布的 Windows 单文件程序安装");
            if (Flag(p,"upgrade")) return LocalUpgrade(source,version);
            using var gate = Enter();
            var active = CurrentInstall();
            var hash = BinaryHash(source);
            if (active != null && Str(active,"sha256") != hash)
                return InstallFailure("VERSION_CONFLICT","已存在其他版本，请用当前版本的 self-update 检查更新，未覆盖现有安装");
            var before = active?.DeepClone().AsObject();
            active ??= Stage(source, hash, version, BuildSequence);
            bool createHost = CheckHost(host) == "missing";
            if (createHost)
            {
                AddHost(host);
                active["hosts"] ??= new Arr();
                var hosts = active["hosts"]!.AsArray();
                if (!hosts.Any(h => SamePath(h!.GetValue<string>(),host))) hosts.Add(host);
            }
            try { Publish(active,before,Flag(p,"terminal"),Flag(p,"migrate")); }
            catch
            {
                if (createHost && CheckHost(host) == "matched") RemoveHost(host);
                throw;
            }
            return Describe(active, host, "installed");
        }

        internal Obj Stage(string source, string digest, string version, long sequence)
        {
            string target = VersionPath(digest);
            Require(IsRegularLocal(target), "版本目录无效");
            if (!File.Exists(target))
            {
                var parent = Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                string temp = Path.Combine(parent.FullName, Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    File.Copy(source, temp, false);
                    Require(BinaryHash(temp) == digest, "复制时安装程序已变化");
                    File.Move(temp, target, false);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            var record = new Obj { ["schema"]=1, ["path"]=target, ["version"]=version, ["sha256"]=digest,
                ["sequence"]=sequence };
            Require(Valid(record), "单文件完整性校验失败");
            return record;
        }
    }
}
