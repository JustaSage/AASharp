// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        // Compare stable and numbered preview builds. Commit metadata is not precedence.
        static bool NewerBuild(string current,string incoming)
        {
            static (Version Base,int Preview)? Parse(string value)
            {
                var match=Regex.Match(value,@"\A([0-9]+\.[0-9]+\.[0-9]+)(?:-preview\.([0-9]+))?(?:\+[a-zA-Z0-9.-]+)?\z");
                if (!match.Success || !Version.TryParse(match.Groups[1].Value,out var number)) return null;
                if (!match.Groups[2].Success) return (number,int.MaxValue);
                return int.TryParse(match.Groups[2].Value,out int index) && index<int.MaxValue ? (number,index) : null;
            }
            return Parse(current) is { } old && Parse(incoming) is { } next && next.CompareTo(old)>0;
        }

        // Explicit local install only. The entrypoint supplies the running single-file
        // image and its own embedded version. No URL or file argument is accepted.
        Obj LocalUpgrade(string source,string version)
        {
            if (!File.Exists(Pointer)) return InstallFailure("NOT_INSTALLED","找不到可升级的 AA#，请先安装");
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
            if (!NewerBuild(Str(active,"version"),version))
                return InstallFailure("VERSION_CONFLICT","只接受更新的本地 AA# 版本，未更改现有安装");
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
