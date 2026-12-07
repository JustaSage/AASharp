using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    const string AppVariable = "MAA_SKILL_APP_PATH";
    static string? AppPath()
    {
#if MAA_HOST
        if (InMaaHost) return Environment.ProcessPath;
#endif
        using var key=Registry.CurrentUser.OpenSubKey("Environment");
        var raw=key?.GetValue(AppVariable,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null) return null;
        string path=raw as string ?? "";
        Require(Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase)
            && File.Exists(path) && File.Exists(Path.ChangeExtension(path,"dll")),"当前用户登记的 MAA 路径失效");
        return Path.GetFullPath(path);
    }

    static Obj RegisterMaa(Obj candidate)
    {
        if (!Flag(candidate,"ok") || Flag(candidate,"registered")) return candidate;
        string path = Str(candidate,"path");
        // Share the registration lock with installations still using Python.
        using var guard = FileLock(Path.Combine(Home,".maa-skill","app-path.lock"));
        var check = FindMaa();
        if (!Flag(check,"ok") || !string.Equals(Str(check,"path"),path,StringComparison.OrdinalIgnoreCase))
            return InstallFailure("MAA_TARGET_CHANGED", "登记期间 MAA 目标发生变化，未修改用户登记");
        using (var key = Registry.CurrentUser.CreateSubKey("Environment"))
        {
            object? old = key.GetValue(AppVariable,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (old == null) key.SetValue(AppVariable,path,RegistryValueKind.String);
            else if (!string.Equals(old as string,path,StringComparison.OrdinalIgnoreCase))
                return InstallFailure("MAA_CONFLICT","当前用户的 MAA 路径已变化，原登记保持不变");
            key.Flush();
        }
        // Read the persistent value again instead of relying on process-local environment variables.
        if (!string.Equals(AppPath(),path,StringComparison.OrdinalIgnoreCase))
            return InstallFailure("MAA_REGISTRATION_MISMATCH","MAA 登记回读不一致，未继续启动");
        candidate["registered"]=true;
        return candidate;
    }
}
