// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static string PrivateMaaExe => Path.Combine(LocalPrograms,"AASharp","MAA","MAA.exe");

    static string? PrivateAppPath(string folder)
    {
        Require(IsRegularLocal(folder),"AA# 专用 MAA 目录不能是链接");
        if (!Path.Exists(folder)) return null;
        Require(Directory.Exists(folder) && CompleteMaa(folder),"AA# 专用 MAA 目录被占用或组件不全，已保留原文件");
        CheckPrivateTree(folder,configOnly:true);
        ValidatePrivateMaa(folder);
        return Path.Combine(folder,"MAA.exe");
    }

    static Obj InspectPrivateMaa(string folder)
    {
        try
        {
            var exe=PrivateAppPath(folder);
            if (exe==null) return new Obj { ["ok"]=true, ["state"]="missing", ["code"]="MAA_MISSING",
                ["path"]=null, ["registered"]=false, ["version"]=null };
            CheckPrivateTree(folder);
            return new Obj { ["ok"]=true,["state"]="registered",["code"]="OK",["registered"]=true,
                ["path"]=exe,["version"]=SupportedMaa,["sha256"]=MaaAsset(WindowsArch).Hash };
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or JsonException or FormatException)
        {
            return InstallFailure("MAA_DESTINATION_OCCUPIED","无法核实 AA# 专用 MAA 及其归属，保留原目录");
        }
    }
}
