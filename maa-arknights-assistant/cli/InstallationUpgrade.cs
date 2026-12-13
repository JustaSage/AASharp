// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        static (Version Base,int Preview)? ParseVersion(string value)
        {
            var match=Regex.Match(value,@"\A([0-9]+\.[0-9]+\.[0-9]+)(?:-preview\.([0-9]+))?(?:\+[a-zA-Z0-9.-]+)?\z");
            if (!match.Success || !Version.TryParse(match.Groups[1].Value,out var number)) return null;
            if (!match.Groups[2].Success) return (number,int.MaxValue);
            return int.TryParse(match.Groups[2].Value,out int index) && index<int.MaxValue ? (number,index) : null;
        }
        static string DisplayVersion((Version Base,int Preview) value) => value.Preview==int.MaxValue
            ? value.Base.ToString() : $"{value.Base}-preview.{value.Preview}";

        // Compare stable and numbered preview builds only after checking file identity.
        // Commit metadata is not precedence. Never display an unparsed version from disk.
        internal static Obj? UpgradeConflict(string current,string incoming,bool requested)
        {
            var installed=ParseVersion(current);
            var candidate=ParseVersion(incoming);
            string relation=installed is {} old && candidate is {} next
                ? next.CompareTo(old) switch { >0=>"newer", <0=>"older", _=>"same" }
                : "unknown";
            if (requested && relation=="newer") return null;
            var (message,action)=relation switch
            {
                "newer"=>("已有旧版 AA#。请等任务结束并退出 MAA，再用这个安装包执行 install --upgrade。","install_upgrade"),
                "same"=>("此安装包与已安装的 AA# 版本号相同，但文件不同。已保留现有版本，请从开始菜单打开 AA#。","use_installed"),
                "older"=>("本机的 AA# 版本比这个安装包新。请从开始菜单打开已安装的 AA#。","use_installed"),
                _=>("无法比较 AA# 版本，安装未改动。请核对已安装的版本和安装包来源。","check_installation")
            };
            var result=InstallFailure("VERSION_CONFLICT",message);
            result["version_relation"]=relation;
            result["next_action"]=action;
            if (installed!=null) result["installed_version"]=DisplayVersion(installed.Value);
            if (candidate!=null) result["candidate_version"]=DisplayVersion(candidate.Value);
            return result;
        }

        // A no-op or a refusal should never ask the player to close a running MAA.
        internal Obj? PreviewLocalUpgrade(string source,string version)
        {
            var active=CurrentInstall();
            if (active==null) return null;
            if (BinaryHash(source)==Str(active,"sha256")) return Describe(active,"","current");
            return UpgradeConflict(Str(active,"version"),version,true) ?? Describe(active,"","upgrade_available");
        }

        // Explicit local install only. The entrypoint supplies the running single-file
        // image and its own embedded version. No URL or file argument is accepted.
        Obj LocalUpgrade(string source,string version)
        {
            var preview=PreviewLocalUpgrade(source,version);
            if (preview==null) return InstallFailure("NOT_INSTALLED","找不到可升级的 AA#，请先安装");
            if (Str(preview,"state")!="upgrade_available") return preview;
            // Recheck every input under the upgrade locks before changing anything.
            using var reservation=new Mutex(false,DesktopMutexName,out bool available);
            if (!available) return InstallFailure("DESKTOP_RUNNING","请先退出正在运行的 AA# 宿主，再升级");
            using var guard=Lock();
            using var gate=Enter();
            var active=CurrentInstall();
            if (active==null) return InstallFailure("NOT_INSTALLED","找不到当前用户的 AA# 安装记录");
            if (Active()) return InstallFailure("BUSY","请等待当前工作流结束");
            using var image=File.OpenRead(source);
            string hash=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(image));
            if (hash==Str(active,"sha256")) return Describe(active,"","current");
            if (UpgradeConflict(Str(active,"version"),version,true) is {} conflict) return conflict;
            string target=VersionPath(hash);
            bool existing=File.Exists(target);
            try
            {
                var next=Stage(source,hash,version,Math.Max(Sequence(active),BuildSequence));
                return ActivateLocked(active,next,false,localInstaller:true);
            }
            finally
            {
                // Publish rolls back registration, shortcut, PATH and any adopted
                // command. Remove only an uncommitted image created by this call.
                if (!existing && File.Exists(target) && IsRegularLocal(target) &&
                    JsonNode.DeepEquals(CurrentInstall(),active) && BinaryHash(target)==hash)
                {
                    File.Delete(target);
                    EmptyFolder(Path.GetDirectoryName(target)!);
                }
            }
        }
    }
}
