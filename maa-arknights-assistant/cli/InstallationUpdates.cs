// SPDX-License-Identifier: CC0-1.0
using System.Reflection;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        const string Releases = "https://github.com/JustaSage/AASharp/releases";
        const int ManifestLimit = 16384;
        static string BuildSetting(string name) => typeof(Cli).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(a => a.Key == name)?.Value ?? "";
        static long BuildSequence => long.TryParse(BuildSetting("AASharpSequence"), out var n) ? n : 0;
        static long Sequence(Obj record) => record["sequence"]?.GetValue<long>() ?? 0;
        static string BinaryAsset => $"AASharp-Setup-win-{WindowsArch}.exe";

        static byte[] Manifest(string source)
        {
            byte[] data = new byte[ManifestLimit + 1];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new HttpClient();
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AASharp/0.3");
            if (source != "") Require(IsRegularLocal(source), "更新清单必须是本地绝对路径");
            using Stream input = source == ""
                ? client.GetStreamAsync($"{Releases}/latest/download/AASharp-win-{WindowsArch}.json", timeout.Token).GetAwaiter().GetResult()
                : File.OpenRead(source);
            int n = input.ReadAtLeastAsync(data, data.Length, throwOnEndOfStream:false, cancellationToken: timeout.Token)
                .AsTask().GetAwaiter().GetResult();
            if (n is 0 or > ManifestLimit) throw new InvalidDataException("无效的更新清单长度");
            return data[..n];
        }

        internal static Obj CheckSignature(byte[] json, string publicKey)
        {
            var options = new JsonDocumentOptions { AllowDuplicateProperties=false, MaxDepth=4 };
            var envelope = JsonNode.Parse(json,documentOptions:options) as Obj ?? throw new InvalidDataException();
            var data = Convert.FromBase64String(Str(envelope,"payload"));
            var signature = Convert.FromBase64String(Str(envelope,"signature"));
            using var key = ECDsa.Create();
            var pub = Convert.FromBase64String(publicKey);
            key.ImportSubjectPublicKeyInfo(pub, out int used);
            if (used != pub.Length || key.KeySize != 256 ||
                !key.VerifyData(data,signature,HashAlgorithmName.SHA256,DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                throw new CryptographicException("签名校验失败");
            var payload = JsonNode.Parse(data,documentOptions:options) as Obj ?? throw new InvalidDataException();
            if (Int(payload,"schema") != 1 || Str(payload,"arch") != WindowsArch || Sequence(payload) < 1 ||
                !Regex.IsMatch(Str(payload,"tag"),@"\Av[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?\z") ||
                !Regex.IsMatch(Str(payload,"sha256"),@"\A[0-9a-f]{64}\z") ||
                !Regex.IsMatch(Str(payload,"source"), @"\A[0-9a-f]{40}\z") ||
                Str(payload,"version") != Str(payload,"tag")[1..] + "+" + Str(payload,"source") ||
                (payload["size"]?.GetValue<long>() ?? 0) is <= 0 or > MaxBinary)
                throw new InvalidDataException("更新清单不完整或架构不匹配");
            return payload;
        }

        static Obj Previous(Obj record)
        {
            var copy = record.DeepClone().AsObject();
            copy.Remove("previous");
            copy.Remove("hosts");
            copy.Remove("versions");
            copy.Remove("shortcut_sha256");
            foreach (var name in new[]{"terminal_owned","terminal_created","terminal_path","terminal_state"}) copy.Remove(name);
            return copy;
        }

        internal Obj Activate(Obj active, Obj candidate, bool rollback)
        {
            // Match setup's lock order when activation races a new install.
            using var guard = Lock();
            using var gate = Enter();
            var fresh = CurrentInstall();
            if (fresh == null || !JsonNode.DeepEquals(fresh,active))
                return InstallFailure("TARGET_CHANGED","更新期间活动版本发生变化，未切换");
            return ActivateLocked(active,candidate,rollback);
        }

        // A retained EXE alone does not imply its bridge was ever installed.
        // Preview is read-only. The commit path repeats this under the install
        // locks, before replacing guides, the Windows entry or the active pointer.
        Obj CheckRollback(Obj active,Obj? candidate)
        {
            string maa="",pending="";
            Obj Report(string code,string message,string next="keep_current")
            {
                bool allowed=code=="ROLLBACK_AVAILABLE";
                var result=allowed ? new Obj { ["ok"]=true,["code"]=code,["state"]="rollback_available",
                    ["message"]=message } : InstallFailure(code,message);
                result["can_rollback"]=allowed;
                result["next_action"]=next;
                if (ParseVersion(Str(active,"version")) is {} current) result["installed_version"]=DisplayVersion(current);
                if (ParseVersion(Str(candidate,"version")) is {} previous) result["candidate_version"]=DisplayVersion(previous);
                if (maa!="") result["maa_version"]=maa;
                if (pending!="") result["pending_maa_version"]=pending;
                return result;
            }
            if (candidate==null) return Report("NO_PREVIOUS_VERSION","本机没有保留上一版 AA#。");
            if (!Valid(candidate)) return Report("INVALID_CANDIDATE","上一版 AA# 文件不完整，已保留当前版本。");
            if (File.Exists(Path.Combine(root,".maa-install.claim")))
                return Report("MAA_INSTALL_BUSY","请等待 MAA 安装结束后重新检查。","check_status");
            string folder=Path.Combine(root,"MAA");
            if (Path.Exists(folder))
            {
                var app=InspectPrivateMaa(folder);
                if (!Flag(app,"registered"))
                    return Report("MAA_DESTINATION_OCCUPIED","无法核对当前 MAA，保留现有版本和配置。","check_installation");
                maa=Str(app,"version");
                // Older registrations predate the list and used only v6.23.3.
                bool Supports(string name)=>candidate["maa_versions"] is Arr versions
                    ? versions.Any(v=>v is JsonValue item && item.TryGetValue<string>(out var version) && version==name)
                    : name=="v6.23.3";
                if (!Supports(maa))
                    return Report("ROLLBACK_MAA_VERSION","上一版 AA# 未确认支持当前 MAA，已保留当前版本和配置。");
                string digest=Str(candidate,"bridge_sha256");
                if (!Regex.IsMatch(digest,@"\A[a-f0-9]{64}\z") || (!ExtensionReady(folder,digest) &&
                    (digest!=BundledDigest || Path.Exists(ExtensionPath(folder,digest)))))
                    return Report("ROLLBACK_COMPONENT_UNAVAILABLE","上一版 AA# 的 MAA 组件缺失或已变动，已保留当前版本和配置。");
                var next=SavedProgramUpdate(folder,maa);
                if (next.State=="unverified")
                    return Report("ROLLBACK_UPDATE_UNVERIFIED","无法核对下次启动时的 MAA 更新，请检查更新设置后重试。","check_updates");
                pending=next.Target;
                if (pending!="" && !Supports(pending))
                    return Report("ROLLBACK_PENDING_UPDATE","MAA 下次启动时将尝试更新，上一版 AA# 未确认支持目标版本。请保留当前 AA#。");
            }
            if (Active()) return Report("BUSY","请等待当前工作流结束后重新检查。","check_status");
            if (DesktopRunning()) return Report("DESKTOP_RUNNING","请等任务完成并退出 MAA 后重新检查。","close_desktop");
            return Report("ROLLBACK_AVAILABLE","已核对上一版 AA#。回退由用户在本机执行。","local_rollback");
        }

        Obj ActivateLocked(Obj active,Obj candidate,bool rollback,bool localInstaller=false)
        {
            // Keep the currently active image and one verified previous pointer.
            if (rollback)
            {
                var check=CheckRollback(active,candidate);
                if (!Flag(check,"can_rollback")) return check;
                candidate["sequence"] = Sequence(active);
            }
            else
            {
                if (!Valid(candidate)) return InstallFailure("INVALID_CANDIDATE","候选版本校验失败");
                if (Active()) return InstallFailure("BUSY","请等待当前工作流结束");
            }
            candidate["previous"] = Previous(active);
            Obj? skills=null;
            // Only the running local installer carries the target version's
            // guide. A rollback uses the validated originals in the checkpoint.
            if (rollback || localInstaller) skills=PublishUpgrade(candidate,active,rollback);
            else Publish(candidate,active);
            var result = Describe(candidate,"",rollback ? "rolled_back" : "updated");
            if (skills!=null) result["skills"]=skills;
            else result["skill_state"]="check_after_restart";
            result["restart_required"] = true;
            return result;
        }

        public Obj Update(Obj p)
        {
            if (p.ContainsKey("view"))
            {
                if (p.Count!=1 || Str(p,"view")!="rollback")
                    return InstallFailure("INVALID_ARGUMENT","回退检查不能与其他操作合并");
                var installed=CurrentInstall();
                return installed==null ? InstallFailure("NOT_INSTALLED","请先安装 AA#。") :
                    CheckRollback(installed,installed["previous"] as Obj);
            }
            if (p.Any(x => x.Key switch
                {
                    "apply" or "rollback" => x.Value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False),
                    "manifest" => x.Value?.GetValueKind() != JsonValueKind.String,
                    _ => true
                }) || (Flag(p,"rollback") && p.Count != 1))
                return InstallFailure("INVALID_ARGUMENT","参数为 apply、manifest 或单独的 rollback");
            var active = CurrentInstall();
            if (active == null) return InstallFailure("NOT_INSTALLED","请先安装单文件版");
            if (Flag(p,"rollback"))
            {
                if (active["previous"] is not Obj previous)
                    return InstallFailure("NO_PREVIOUS_VERSION","尚无可回滚的版本");
                return Activate(active,Previous(previous),true);
            }

            string key = BuildSetting("AASharpUpdateKey");
            if (key == "" || BuildSequence < 1)
                return InstallFailure("UPDATE_KEY_UNAVAILABLE","当前构建未配置发布公钥或版本序号，未下载或执行任何更新");
            string source = Str(p,"manifest");
            try
            {
                var candidate = CheckSignature(Manifest(source),key);
                string hash = Str(candidate,"sha256");
                long size = candidate["size"]!.GetValue<long>();
                string version = Str(candidate,"version");
                if (hash == Str(active,"sha256")) return Describe(active,"","current");
                if (Sequence(candidate) <= Math.Max(Sequence(active),BuildSequence))
                    return InstallFailure("UPDATE_REPLAY","已拒绝旧清单或重复序号");
                if (!Flag(p,"apply"))
                    return new Obj { ["ok"]=true, ["state"]="available", ["code"]="OK", ["version"]=version,
                        ["size"]=size, ["sha256"]=hash, ["source"]=Str(candidate,"source") };

                string temp = Path.Combine(root,Guid.NewGuid().ToString("N") + ".exe");
                try
                {
                    using (var output = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        if (source == "")
                            DownloadVerified(new Uri($"{Releases}/download/{Str(candidate,"tag")}/{BinaryAsset}"),output,size,hash);
                        else
                        {
                            string binary = Path.Combine(Path.GetDirectoryName(source)!, BinaryAsset);
                            Require(IsRegularLocal(binary), "本地签名清单同目录缺少安装程序");
                            using var input = File.OpenRead(binary);
                            CopyVerified(input,output,size,hash);
                        }
                    }
                    var info = FileVersionInfo.GetVersionInfo(temp);
                    if (info.ProductName != "AA#" || info.ProductVersion != version)
                        return InstallFailure("INVALID_CANDIDATE","安装程序版本不匹配，保留当前版本");
                    return Activate(active,Stage(temp,hash,version,Sequence(candidate)),false);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException or InvalidDataException
                                      or InvalidOperationException or ArgumentException or OverflowException)
            { return InstallFailure("UNTRUSTED_RELEASE","签名、架构、长度或 SHA-256 校验失败，未切换版本"); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
            { return InstallFailure("UPDATE_OFFLINE","无法获取官方更新，保留当前版本"); }
        }
    }
}
