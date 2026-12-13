// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    const string MaaOwner=".aasharp-owner.json";
    const string MaaFiles=".aasharp-package.json";
    const int MaaManifestLimit=32*1024*1024;

    static bool SafePrivateName(string name) =>
        !name.Equals(MaaOwner,StringComparison.OrdinalIgnoreCase) && !name.Equals(MaaFiles,StringComparison.OrdinalIgnoreCase)
        && !name.Split('/')[0].Equals(ExtensionFolder,StringComparison.OrdinalIgnoreCase)
        && !name.Contains('\\') && name.Split('/').All(part=>part.Length>0 && !part.EndsWith('.') &&
            !part.EndsWith(' ') && part.IndexOfAny(Path.GetInvalidFileNameChars())<0);

    // Run only on freshly extracted files from the exact length- and SHA-pinned ZIP.
    // Inventory names come from the archive, never from a scan of the user's directory.
    static void RecordPrivateMaa(string folder,string destination,IEnumerable<string> names,Action<int>? checkedFile=null)
    {
        Require(IsRegularLocal(folder) && IsRegularLocal(destination) && CompleteMaa(folder),"MAA 暂存目录不完整");
        var files=new Obj();
        foreach (string name in names)
        {
            string path=Path.Combine(folder,name);
            Require(SafePrivateName(name) && IsRegularLocal(path),"MAA 清单包含无效路径");
            files.Add(name,BinaryHash(path));
            checkedFile?.Invoke(files.Count);
        }
        Require(RequiredMaaFiles.All(files.ContainsKey),"MAA 清单不完整");
        var core=new Obj();
        foreach (string file in RequiredMaaFiles) core[file]=Str(files,file);
        string manifest=Path.Combine(folder,MaaFiles);
        static void Save(string file,Obj data,int limit)
        {
            using var stream=File.Open(file,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            JsonSerializer.Serialize(stream,data);
            Require(stream.Length<=limit,"MAA 安装清单过大");
        }
        Save(manifest,files,MaaManifestLimit);
        Save(Path.Combine(folder,MaaOwner),new Obj {
            ["schema"]=1,["owner"]="JustaSage.AASharp",["directory"]=Path.GetFullPath(destination),
            ["version"]=SupportedMaa,["arch"]=WindowsArch,["archive_sha256"]=MaaAsset(WindowsArch).Hash,
            ["files_sha256"]=BinaryHash(manifest),["core"]=core
        },16384);
    }

    static string ValidatePrivateMaa(string folder)
    {
        string marker=Path.Combine(folder,MaaOwner),manifest=Path.Combine(folder,MaaFiles);
        Require(IsRegularLocal(marker) && File.Exists(marker) && IsRegularLocal(manifest) && File.Exists(manifest)
            && new FileInfo(manifest).Length is >0 and <=MaaManifestLimit,"缺少 AA# 安装的 MAA 归属记录");
        var owner=ReadObject(marker,16384);
        string version=Str(owner,"version");
        Require(owner!=null && Int(owner,"schema")==1 && Str(owner,"owner")=="JustaSage.AASharp" &&
            string.Equals(Str(owner,"directory"),Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase) &&
            version is SupportedMaa or PreviousMaa && Str(owner,"arch")==WindowsArch &&
            Str(owner,"archive_sha256")==MaaAsset(WindowsArch,version).Hash && BinaryHash(manifest)==Str(owner,"files_sha256") &&
            owner["core"] is Obj core && RequiredMaaFiles.All(file=>BinaryHash(Path.Combine(folder,file))==Str(core,file)
                || (file==RuntimeFile && ReadRuntime(folder,folder,Str(core,file)).Digest.Length!=0)),
            "AA# 安装的 MAA 归属记录或必要组件不匹配");
        return version;
    }

    static void CheckPrivateTree(string folder,bool configOnly=false)
    {
        var pending=new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.TryPop(out var current))
        foreach (var item in current.EnumerateFileSystemInfos())
        {
            Require(!item.Attributes.HasFlag(FileAttributes.ReparsePoint),"MAA 目录包含链接，保留原件");
            if (item is DirectoryInfo sub && (!configOnly || current.FullName!=folder ||
                sub.Name.Equals("config",StringComparison.OrdinalIgnoreCase))) pending.Push(sub);
        }
    }

    // Called while NativeInstall owns the per-installation lock. Move data out of
    // the activation path before deleting byte-identical distribution files only.
    static bool RemovePrivateMaa(string root,string previousExtension="")
    {
        try
        {
            if (!IsRegularLocal(root) || !Path.GetFileName(root).Equals("AASharp",StringComparison.OrdinalIgnoreCase))
                return false;
            string folder=Path.Combine(root,"MAA");
            if (PrivateAppPath(folder)==null) return true;
            CheckPrivateTree(folder);
            var files=ReadObject(Path.Combine(folder,MaaFiles),MaaManifestLimit);
            Require(files!=null && RequiredMaaFiles.All(files.ContainsKey),"MAA 清单不完整");
            Require(files.All(kv=>SafePrivateName(kv.Key)),"MAA 的包文件名无效");
            // A loaded Windows executable cannot be opened for exclusive writing.
            using (File.Open(Path.Combine(folder,"MAA.exe"),FileMode.Open,FileAccess.ReadWrite,FileShare.None)) { }
            using var removal=ChangeRuntime(folder,folder,"");
            string backups=Path.Combine(root,"backups");
            string saved=Path.Combine(backups,"MAA-"+Guid.NewGuid().ToString("N"));
            if (!IsRegularLocal(saved)) return false;
            bool created=!Directory.Exists(backups);
            Directory.CreateDirectory(backups);
            Directory.Move(folder,saved);
            removal?.Commit(saved);
            RemoveExtension(saved,previousExtension);
            var dirs=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name,_) in files)
            {
                if (name.Split('/')[0].ToLowerInvariant() is "config" or "debug" or "logs" or "cache" or "userdata" or "data")
                    continue;
                string path=Path.Combine(saved,name);
                if (!IsRegularLocal(path) || !File.Exists(path) || BinaryHash(path)!=Str(files,name)) continue;
                File.Delete(path);
                for (string? parent=Path.GetDirectoryName(path);parent!=null && parent!=saved;parent=Path.GetDirectoryName(parent))
                    dirs.Add(parent);
            }
            foreach (string name in new[]{MaaOwner,MaaFiles}) File.Delete(Path.Combine(saved,name));
            foreach (string dir in dirs.OrderByDescending(d=>d.Length).Append(saved))
                if (IsRegularLocal(dir) && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir,false);
            if (created && IsRegularLocal(backups) && !Directory.EnumerateFileSystemEntries(backups).Any())
                Directory.Delete(backups,false);
            return true;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException
                                  or JsonException or ArgumentException or FormatException)
        { return false; }
    }
}
