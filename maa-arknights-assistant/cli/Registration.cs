using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    static string? AppPath()
    {
        using var key=Registry.CurrentUser.OpenSubKey("Environment");
        var raw=key?.GetValue("MAA_SKILL_APP_PATH",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null) return null;
        string path=raw as string ?? "";
        Require(Path.IsPathFullyQualified(path) && Path.GetFileName(path).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase)
            && File.Exists(path) && File.Exists(Path.ChangeExtension(path,"dll")),"当前用户登记的 MAA 路径失效");
        return Path.GetFullPath(path);
    }
}
