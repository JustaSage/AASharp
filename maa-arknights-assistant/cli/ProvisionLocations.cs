// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static string PrivateMaaExe => Path.Combine(LocalPrograms,"AASharp","MAA","MAA.exe");

    static string? PrivateAppPath(string folder)=>PrivateAppPath(folder,out _);

    static string? PrivateAppPath(string folder,out string version)=>PrivateAppPath(folder,out version,out _);

    static string? PrivateAppPath(string folder,out string version,out bool upgraded)
    {
        version="";
        upgraded=false;
        Require(IsRegularLocal(folder),"MAA 安装目录不能是链接");
        if (!Path.Exists(folder)) return null;
        Require(Directory.Exists(folder) && CompleteMaa(folder),"MAA 安装目录被占用或组件不全，已保留原文件");
        CheckPrivateTree(folder,configOnly:true);
        version=ValidatePrivateMaa(folder,out upgraded);
        return Path.Combine(folder,"MAA.exe");
    }

    static Obj InspectPrivateMaa(string folder)
    {
        try
        {
            var exe=PrivateAppPath(folder,out string version);
            if (exe==null) return new Obj { ["ok"]=true, ["state"]="missing", ["code"]="MAA_MISSING",
                ["path"]=null, ["registered"]=false, ["version"]=null };
            CheckPrivateTree(folder);
            string digest=PackageRuntime(folder,folder).Digest;
            return new Obj { ["ok"]=true,["state"]="registered",["code"]="OK",["registered"]=true,
                ["auto_load"]=ExtensionReady(folder,digest),
                ["path"]=exe,["version"]=version,["sha256"]=MaaAsset(WindowsArch,version).Hash };
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or JsonException or FormatException)
        {
            return InstallFailure("MAA_DESTINATION_OCCUPIED","无法核实 AA# 安装的 MAA 及其归属，保留原目录");
        }
    }
}
