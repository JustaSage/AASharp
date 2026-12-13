// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;
using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
#if AASHARP_FIXTURE || FLOW_FIXTURE
    // Integration tests must never register an app/path on the developer's account.
    static string LocalPrograms => Path.Combine(Dir,"Programs");
    static NativeInstall Distribution => new(Path.Combine(LocalPrograms,"AASharp"),Path.Combine(Dir,"fixture-home"));
#else
    static string LocalPrograms => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
    static NativeInstall Distribution => new(Path.Combine(LocalPrograms, "AASharp"), Home,
        Registry.CurrentUser, Environment.GetFolderPath(Environment.SpecialFolder.Programs),notifyEnvironment:true,
        stateDirectory:Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AASharp","state"));
#endif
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

    static Obj McpConfig()
    {
        var args = new Arr();
        string command = Distribution.McpCommand();
        if (Path.GetFileName(command).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
            args.Add(Path.GetFullPath(Environment.GetCommandLineArgs()[0]));
        args.Add("mcp");
        return new Obj { ["mcpServers"] = new Obj {
            ["maa-gui"] = new Obj { ["command"] = command, ["args"] = args }
        }};
    }

    // Shared with the dependency installer, which can run without a desktop host.
    static Obj Problem(string code,string message,string stage="request",string next="inspect",bool user=false)
        => new() { ["ok"]=false, ["state"]=user?"waiting_for_user":"needs_attention", ["code"]=code,
            ["stage"]=stage, ["message"]=message, ["error"]=message, ["requires_user"]=user, ["retryable"]=false,
            ["next_action"]=next };

    static bool AccessDenied(Exception ex) => ex is UnauthorizedAccessException or System.Security.SecurityException
        or System.ComponentModel.Win32Exception { NativeErrorCode: 5 or 740 or 1260 };

    static Obj PermissionDenied(string stage) => Problem("PERMISSION_DENIED",
        "访问被拒绝。请核对当前用户和宿主权限，暂停操作，不要重复提交。",stage,"review_host_policy",true);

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

        // The same standalone document ships in the installer and in the repository.
        static readonly Lazy<string> Guide = new(() =>
        {
            using var stream = typeof(Cli).Assembly.GetManifestResourceStream("AA.Skill.md")
                ?? throw new InvalidDataException("缺少 AA# 技能说明");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().ReplaceLineEndings("\n");
        });

        static string GuideState(byte[] bytes)
        {
            // Git checkouts may have CRLF. Only accept exact known releases, never a name or a prefix.
            string text = Encoding.UTF8.GetString(bytes).Replace("\r\n", "\n");
            if (text == Guide.Value) return "matched";
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))) switch
            {
                "b888e0d9c789f629122242a4992f6c28d04880c838dbd9c299485965757419fc" or // 97a9d4f
                "4d41a1dc58a8d54ca6d6799b58c5e0659b0442b0e816392e97ef537b10db3fe4" or // f07f0ba
                "1db6022991099a61019f9cb1daafd52ff5b609e0767ea13a51974c232c9376a8" or // cda64d2
                "9ed84dedb491cc4f2d52f4094ca0ac147821be66da31e3dcb1ae4862af8ebdd8" or // 7049b9f
                "af43911d553754b97d159a72fa1bddcc4713b5bbd6bb9ef1694424c73aa8b75a" or // a55f276
                "7c45fb72c2b516c2c9b79d20d5b12e0eadb70977bf0628b5b2ad9c19e89d568d" or // fdd89d6
                "965157d87b8b9c9437e3137d4a2602a2e088c8f46a05fe910aef66d049a9ed6a" or // 380f473
                "5c47bd418968e2964cff39e87b68e05b0a3a66efdfd0a28372c9139dcb37d420" or // e9af334
                "4fa4f5ab673daeea3baf373db2255e21868febd292bae0743bef65b46aaacc82" or // 2c30a86
                "52195668afb2bada5359c44f747f817e18ed3e2735ef7f9df67e0e92a0d735a2" or // 8a83e7a
                "e0745e52c92b023ec18c364721bb3bb32f2fd805be2cb43a80641b9613fb875c" or // a6c7f33
                "568ed851de47c4346155a50da22f725dda1cd6dd3fcc138383e25c08fa1e11e3" or // de48c2d
                "3803617849df4329736dc00c40a0cd77f686d51c3167a3885ecd559e3af2eddd" or // d2dacad
                "3929578e46acc855b78555e303c65c1ecae83cbece1e4e18549a95a735ff1278" or // 45d057b
                "1ca5d0f4024b7e0baa3861a54dc036315a5b857975589209b9b6eef354afb611" or // 878f26b
                "5d3244afa6847b7b32f9aa4f23ddc2791dc15479bee8863b5bb4bfdff06badbe" or // e232d6f
                "62a389457171255999dcc8f0afcf253f5c3da8bba1a3bef98413f44007c9fdd1" or // 6f5cc41
                "df52b713e80fe5ca3f903860e18024e89fcfa2da85824e10fc1b436389b5f0be" or // e38286d
                "85a3dfdceca8b2190e3617a9a53caf70b12a985606270f5a682d2c0bf299f9b4" or // 3e1fb02
                "ff4426c36c6c788f4859dffd1ffd049a74c74f76f032f6fc9d8fb7ef173547bf" or // 9e3d7b0
                "405eefd57c14b942859469cffa40fb17c0ae384f7eb2d2cbc8505626ef08534f" or // 0acd7f1
                "9a697d82a93cb90d8024ac47b500d22941b2a871bad83c06e95c0941ce1400a9" or // b4bc485
                "550e73a92049407935d6a0eb56cb97f74e4551cb6ece7e14cf69ed55ba552dcf" or // fb3f108
                "6086c56ccb5caef17f6a0b831230b5c8d86ddac29e5c4b51b7aae56a965cbb66" or // d8d449e
                "394d27ca2297cd15b295ef3dd9d2ca0b98d4fd469bb34a61e8af66c7d697f564" or // ef4cfe8
                "4ef66c683c77ae5ed1ee39b9df1ad90f76400407a50e754d042851b76fbf181c" or // 6875927
                "18dc1fa35cd8920d85bc720430f63dc979be86084dcc15ed4bf8ff4b08f2b917" or // 274e172
                "9327fab830c0e15a68eb1e1a417a2a053dbcf3a43ed12fc0d2e1ee0d6d7b185a" or // df1a180
                "dda9eb895fac7af3a5f88cd59a7e9d488cd72bb2f506c741faea2956d221fc6a" or // 39a1436
                "72434d2448a54fce9ba91c2609c0d6d00405e8a04a327e5606f54ce3f6f9ed15" or // preview 9
                "8f325666beb31f91a1f44c7c01c36bd6b6c1f1bffec73f29ab3cc495c1428bd6" or // previews 7–8
                "c29835a51777f4b845d33a84e54de27135f3404cd867975acc59f02fe77befad" or // preview 6
                "1c00d912d213ea70c77b3ba7f2b04b4046f7aa0410f020a77789060cb70748cc" or // preview 5
                "32c2381dedbe7b1ddf5f3909163ae693384115e6bdb0a20e3c7a2b199882a3f6" or // embedded previews 1–4
                "49894b2ad09ed29aee2be0051a78f5adae9a66b73f03871dc1f4044eeae30b51" or // a6d8ac4
                "8f501900982d60604b918267eeb8653eb650942489f5ef4b86a1aef594229f53" or // e54add7
                "9a7e21e6ffc40d47ca2c3440966d8b3ba0abc28cee833849a6304f0c336df926" or // 2160fe3
                "7f07f5513c89d4458e1bfefed9ecaf7eeec232de1be6f69fa48fe71549b63f90" or // 0162acc
                "4a4ad28e682169f46473d745894d3b2e03c8a750a604610c7dc3ee704166adc0" or // a9db74e
                "511f0980e4357f30dd90b5cc88a2f066ab70ad02371eabb38ba6092cb44f5056" or // d201f1d
                "7bf5801a0c1dd32282d2d65fea61e8c8d1ccb679f8166c59148a69939e78c8c7" or
                "609c49dd7bef6d5fa93c24ef167c41d520db2bbf659521a6a0fb655963608787" or // through e48794a
                "a64bb84ea18fac6463afd84d992b4de53d9e4c1b57ccbdca5e1cfa89d2ca3d08" => "official_previous", // through 5598c87
                _ => "conflict"
            };
        }

        string DesktopSkill()
        {
            string folder = Path.Combine(home,"Doubao");
            return Directory.Exists(folder) && IsRegularLocal(folder) &&
                (Directory.Exists(Path.Combine(folder,"skills")) || Directory.Exists(Path.Combine(folder,"chats")))
                ? Path.Combine(folder,"skills",Skill) : "";
        }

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
            // Uninstall removes only our guide. An older source-based install can still
            // have scripts or user notes in the same directory. Never replace those.
            if (IsRegularLocal(file) && !Path.Exists(file) && SamePath(host,DesktopSkill()))
                return "missing_guide";
            return IsRegularLocal(file) && File.Exists(file) && new FileInfo(file).Length <= 16384
                ? GuideState(File.ReadAllBytes(file)) : "conflict";
        }

        void AddHost(string host)
        {
            string parent = Path.GetDirectoryName(host)!;
            Directory.CreateDirectory(parent);
            var stage = Directory.CreateDirectory(Path.Combine(parent, ".aa-stage-" + Guid.NewGuid().ToString("N")));
            try
            {
                File.WriteAllText(Path.Combine(stage.FullName, "SKILL.md"), Guide.Value, new UTF8Encoding(false));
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

        bool ManagedImage => Self.StartsWith(Path.Combine(root,"versions")+Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

        internal string McpCommand()
        {
            // Resolve the active, hash-checked binary even when the caller is
            // a retained image from before an update or rollback.
            var current=CurrentInstall();
            if (current!=null) return Str(current,"path");
            Require(!ManagedImage,"原入口已失效，请从当前安装的 AA# 重新复制 MCP 配置。");
            return Self;
        }

        static readonly Lazy<string> CommandHash=new(()=>BinaryHash(Self));

        internal bool CurrentMcpClient()
        {
            // Check on each tool call, including in a long-lived stdio client.
            // Never hand a request or the caller's streams to another process.
            Require(IsRegularLocal(Pointer),"安装记录路径异常");
            var current=ReadObject(Pointer,128*1024);
            if (current==null) return !ManagedImage;
            string hash=Str(current,"sha256");
            bool matching=Str(current,"version")==BuildVersion;
            if (matching && Int(current,"schema")==1 && Regex.IsMatch(hash,@"\A[a-f0-9]{64}\z") &&
                SamePath(Self,Str(current,"path")) && SamePath(Self,VersionPath(hash)) &&
                IsRegularLocal(Self) && CommandHash.Value==hash) return true;
            Require(Int(current,"schema")==1 && Valid(current),"无法核实当前安装，请检查 AA# 安装记录。");
            return matching && IsRegularLocal(Self) && CommandHash.Value==hash;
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
            result.Remove("maa_versions");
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
                return UpgradeConflict(Str(active,"version"),version,false)!;
            var before = active?.DeepClone().AsObject();
            active ??= Stage(source, hash, version, BuildSequence);
            string integration = PublishWithGuide(active,before,host,Flag(p,"terminal"),Flag(p,"migrate"));
            var result = Describe(active,host,"installed");
            if (host.Length==0) result["doubao_skill"] = integration;
            return result;
        }

        string PublishWithGuide(Obj record,Obj? prior,string requested="",bool terminal=false,bool migrate=false)
        {
            string host = requested.Length>0 ? requested : DesktopSkill();
            string state = CheckHost(host);
            if (requested.Length>0) Require(state!="conflict","宿主目录已变化，保留原文件");
            string file = Path.Combine(host,"SKILL.md");
            string stage = file+"."+Guid.NewGuid().ToString("N")+".tmp";
            string backup = stage+".bak";
            bool created=false,replaced=false,committed=false;
            try
            {
                if (state=="missing")
                {
                    AddHost(host);
                    created=true;
                }
                else if (state is "official_previous" or "missing_guide")
                {
                    // Full repository copies can contain user files. Only replace SKILL.md.
                    File.WriteAllText(stage,Guide.Value,new UTF8Encoding(false));
                    Require(CheckHost(host)==state,"技能说明已被修改，保留原文件");
                    if (state=="missing_guide")
                    {
                        File.Move(stage,file);
                        created=true;
                    }
                    else
                    {
                        File.Replace(stage,file,backup);
                        replaced=true;
                        Require(GuideState(File.ReadAllBytes(backup))==state,"技能说明已被修改，保留原文件");
                    }
                }
                if (created || replaced || state=="matched")
                {
                    record["hosts"] ??= prior?["hosts"]?.DeepClone() ?? new Arr();
                    var hosts=record["hosts"]!.AsArray();
                    if (!hosts.Any(h=>SamePath(h!.GetValue<string>(),host))) hosts.Add(host);
                }
                Publish(record,prior,terminal,migrate);
                committed=true;
                return created || replaced ? "matched" : state;
            }
            finally
            {
                if (created && !committed) RemoveHost(host);
                if (replaced && !committed && CheckHost(host)=="matched") File.Replace(backup,file,null);
                if (replaced && committed) File.Delete(backup);
                if (state is "official_previous" or "missing_guide" && File.Exists(stage)) File.Delete(stage);
            }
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
