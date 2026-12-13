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

    // A saved update name can outlive its package. Only consider a local
    // official-format file for the running version, architecture and target.
    // Presence is evidence of a pending restart, not proof of package integrity.
    static bool ProgramVersion(string value)=>Regex.IsMatch(value,@"\Av(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z");
    internal static Obj? ProgramStatus(Version running,string? target,string? package,string folder)
    {
        if (running.Build<0 || running.Revision>0 || package==null) return null;
        string current="v"+running.ToString(3);
        if (!ProgramVersion(current)) return null;
        var result=new Obj { ["running_version"]=current, ["state"]=package=="" ? "no_package" : "unverified" };
        if (package=="" || target==null || !ProgramVersion(target) ||
            Version.Parse(target[1..])<=Version.Parse(current[1..]) || WindowsArch=="") return result;
        foreach (string name in new[]{ $"MAAComponent-OTA-{current}_{target}-win-{WindowsArch}.zip",
            $"MAA-{target}-win-{WindowsArch}.zip" })
        {
            string local=Path.Combine(folder,name);
            if (!string.Equals(package,name,StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(package,local,StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsRegularLocal(local) || !File.Exists(local) || new FileInfo(local).Length==0) return result;
            return PendingProgram(current,target);
        }
        return result;
    }

    static Obj PendingProgram(string running,string target)=>new() {
        ["running_version"]=running, ["state"]="restart_pending", ["target_version"]=target,
        ["known_version"]=target==SupportedMaa
    };

    // A stopped MAA may already have queued a different version. Examine
    // only the two update fields of the registered copy. Do not return raw
    // configuration data, the package name or a path, even on parse errors.
    static (string State,string Target) SavedProgramUpdate(string folder,string installed)
    {
        const string missing="no_package",unknown="unverified";
        string primary=Path.Combine(folder,"config","gui.new.json");
        foreach (string file in new[]{primary,primary+".bak"})
        {
            try
            {
                if (!IsRegularLocal(file)) return (unknown,"");
                using var input=File.OpenRead(file);
                if (input.Length is <=0 or >4*1024*1024) return (unknown,"");
                using var document=JsonDocument.Parse(input,new() {AllowDuplicateProperties=false});
                var root=document.RootElement;
                if (root.ValueKind!=JsonValueKind.Object) return (unknown,"");
                if (!root.TryGetProperty("Update",out var update)) return (missing,"");
                if (update.ValueKind!=JsonValueKind.Object) return (unknown,"");
                if (!update.TryGetProperty("UpdatePackage",out var package)) return (missing,"");
                if (package.ValueKind!=JsonValueKind.String) return (unknown,"");
                if (package.ValueEquals("")) return (missing,"");
                if (!update.TryGetProperty("Name",out var target) || target.ValueKind!=JsonValueKind.String)
                    return (unknown,"");
                var report=ProgramStatus(Version.Parse(installed[1..]),target.GetString(),package.GetString(),folder);
                return (Str(report,"state",unknown),Str(report,"target_version"));
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                // A backup may supply the next launch only if the primary is absent.
                continue;
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
            { return (unknown,""); }
        }
        return (missing,"");
    }

    static Obj SavedProgramReport(string folder,string version)
    {
        var next=SavedProgramUpdate(folder,version);
        var report=new Obj { ["source"]="saved", ["installed_version"]=version, ["state"]=next.State };
        if (next.Target!="")
        {
            report["target_version"]=next.Target;
            report["known_version"]=next.Target==SupportedMaa;
        }
        return report;
    }

    static Obj MaaInventory()
    {
        string folder=Path.GetDirectoryName(PrivateMaaExe)!;
        var result=EnsureMaa(false);
        if (Flag(result,"registered")) result["program_update"]=SavedProgramReport(folder,Str(result,"version"));
        return result;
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
