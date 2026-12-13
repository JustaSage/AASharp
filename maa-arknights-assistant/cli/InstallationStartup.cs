// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    // MAA's own auto-start, scheduled wake and restarts all run the same apphost.
    // Extend only its per-app .NET configuration. Keep the original libloader first.
    const string ExtensionFolder=".aasharp";
    const string RuntimeFile="MAA.runtimeconfig.json";
    const string BridgeName="MaaGuiBridge.dll";
    const string StockHooks="\"libloader\"";
    static readonly UTF8Encoding RuntimeUtf8=new(false,true);
    static string HashBytes(byte[] bytes)=>Convert.ToHexStringLower(SHA256.HashData(bytes));

    static string ExtensionPath(string folder,string digest)
    {
        Require(Regex.IsMatch(digest,@"\A[a-f0-9]{64}\z") && !folder.Contains(';'),"AA# 组件位置无效");
        string path=Path.Combine(folder,ExtensionFolder,digest,BridgeName);
        Require(IsRegularLocal(path),"AA# 组件目录不能包含链接");
        return path;
    }

    static string HookValue(string folder,string digest)=>JsonSerializer.Serialize("libloader;"+ExtensionPath(folder,digest));

    sealed record RuntimeState(string Original,string Digest,byte[] Bytes);
    static RuntimeState ReadRuntime(string folder,string destination,string expected)
    {
        string path=Path.Combine(folder,RuntimeFile);
        Require(IsRegularLocal(path) && new FileInfo(path).Length is >0 and <=65536,"MAA 启动配置不完整");
        var bytes=File.ReadAllBytes(path);
        string text=RuntimeUtf8.GetString(bytes);
        if (HashBytes(bytes)==expected) return new(text,"",bytes);
        // Reverse exactly our one-token change. Any other edit, including another
        // path, a second hook, or a changed byte elsewhere, invalidates ownership.
        string hooks=Str(JsonNode.Parse(bytes,documentOptions:new() {AllowDuplicateProperties=false})?
            ["runtimeOptions"]?["configProperties"],"STARTUP_HOOKS");
        string digest=Path.GetFileName(Path.GetDirectoryName(hooks)) ?? "";
        string token=HookValue(destination,digest);
        string original=text.Replace(token,StockHooks,StringComparison.Ordinal);
        Require(hooks=="libloader;"+ExtensionPath(destination,digest) && HashBytes(RuntimeUtf8.GetBytes(original))==expected,
            "MAA 启动配置已更改，保留原件");
        return new(original,digest,bytes);
    }

    static RuntimeState PackageRuntime(string folder,string destination)
    {
        var owner=ReadObject(Path.Combine(folder,MaaOwner),16384);
        return ReadRuntime(folder,destination,Str(owner?["core"],RuntimeFile));
    }

    static bool ExtensionReady(string folder,string digest)
    {
        if (digest.Length==0) return false;
        string path=ExtensionPath(folder,digest);
        return File.Exists(path) && new FileInfo(path).Length is >0 and <16777216 && BinaryHash(path)==digest;
    }

    // The native package is the only source of extension bytes. No search path,
    // machine-wide settings or separate download is used for the managed copy.
    static readonly Lazy<byte[]?> BundledExtension=new(()=>
    {
        using var input=typeof(Cli).Assembly.GetManifestResourceStream(BridgeName);
        if (input==null) return null; // MAA host assembly and test doubles
        using var buffer=new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    });
    static string BundledDigest=>BundledExtension.Value is { } bytes ? HashBytes(bytes) : "";

    static string InstalledDigest(string destination)
    {
        if (BundledDigest.Length==0 || !string.Equals(destination,Path.GetDirectoryName(PrivateMaaExe),
            StringComparison.OrdinalIgnoreCase)) return "";
        var current=InstalledAssistant(new());
        if (!Flag(current,"ok")) return "";
        Require(Str(current,"sha256")==BinaryHash(Self) && Str(current,"bridge_sha256")==BundledDigest,
            "请通过已安装的 AA# 打开 MAA");
        return BundledDigest;
    }

    static void WriteManagedFile(string path,byte[] bytes,byte[]? previous)
    {
        Require(IsRegularLocal(path),"AA# 目标文件不能是链接");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using (var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { f.Write(bytes); f.Flush(true); }
            if (previous!=null)
                Require(IsRegularLocal(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(previous),
                    "MAA 启动配置已更改，保留原件");
            File.Move(temp,path,previous!=null);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    static void RemoveExtension(string folder,string digest)
    {
        if (digest.Length==0) return;
        try
        {
            if (!ExtensionReady(folder,digest)) return;
            string path=ExtensionPath(folder,digest);
            File.Delete(path);
            foreach (string dir in new[]{Path.GetDirectoryName(path)!,Path.Combine(folder,ExtensionFolder)})
                if (IsRegularLocal(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        { /* Never remove user files or invalidate a committed activation during cleanup. */ }
    }

    sealed class RuntimeEdit(string folder,RuntimeState before,byte[] after,string added) : IDisposable
    {
        bool committed;
        public void Commit(string? moved=null,string keep="")
        {
            committed=true;
            if (before.Digest!=keep) RemoveExtension(moved??folder,before.Digest);
        }
        public void Dispose()
        {
            if (committed) return;
            WriteManagedFile(Path.Combine(folder,RuntimeFile),before.Bytes,after);
            RemoveExtension(folder,added);
        }
    }

    // Caller holds install.lock and has validated ownership, or is finishing a
    // fresh, hash-pinned extraction. A failed registry/pointer commit rolls back.
    static RuntimeEdit? ChangeRuntime(string folder,string destination,string digest)
    {
        var before=PackageRuntime(folder,destination);
        bool add=digest.Length!=0 && !ExtensionReady(folder,digest);
        if (before.Digest==digest && !add) return null;
        if (folder==destination)
        {
            using var check=File.Open(Path.Combine(folder,"MAA.exe"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        }
        string config=before.Original;
        if (digest.Length!=0)
        {
            int at=config.IndexOf(StockHooks,StringComparison.Ordinal);
            Require(at>=0 && at==config.LastIndexOf(StockHooks,StringComparison.Ordinal) &&
                Str(JsonNode.Parse(RuntimeUtf8.GetBytes(config))?["runtimeOptions"]?["configProperties"],"STARTUP_HOOKS")=="libloader",
                "该版本的 MAA 未验证过自动加载，保留原配置");
            config=config.Replace(StockHooks,HookValue(destination,digest),StringComparison.Ordinal);
        }
        if (add)
        {
            string target=ExtensionPath(folder,digest);
            Require(BundledDigest==digest && !Path.Exists(target),"AA# 组件不匹配，保留原件");
            WriteManagedFile(target,BundledExtension.Value!,null);
        }
        if (before.Digest==digest) return null; // repaired missing bytes
        byte[] after=RuntimeUtf8.GetBytes(config);
        try { WriteManagedFile(Path.Combine(folder,RuntimeFile),after,before.Bytes); }
        catch { if (add) RemoveExtension(folder,digest); throw; }
        return new RuntimeEdit(folder,before,after,add?digest:"");
    }

    sealed partial class NativeInstall
    {
        void CommitRuntime(RuntimeEdit? change,Obj record,Obj? prior)
        {
            string active=Str(record,"bridge_sha256");
            string previous=Str(record["previous"] as Obj,"bridge_sha256");
            change?.Commit(keep:active=="" ? "" : previous);
            // Keep the verified rollback image while it is selectable. Retire
            // only a known, byte-identical component of this managed copy.
            string expired=Str(prior?["previous"] as Obj,"bridge_sha256");
            if (expired!="" && expired!=active && expired!=previous && Str(prior,"bridge_sha256")!="")
                RemoveExtension(Path.Combine(root,"MAA"),expired);
        }

        RuntimeEdit? PrepareRuntime(Obj record,Obj? prior)
        {
            // Only an installer of this exact version can supply new bytes.
            // Going back to an older installer without this feature restores stock.
            if (Str(record,"version")==BuildVersion && BundledDigest.Length>0 && File.Exists(Self) &&
                BinaryHash(Self)==Str(record,"sha256"))
            {
                record["bridge_sha256"]=BundledDigest;
                record["maa_versions"]=new Arr(PreviousMaa,SupportedMaa);
            }
            string digest=Str(record,"bridge_sha256");
            if (digest=="" && Str(prior,"bridge_sha256")=="") return null;
            string folder=Path.Combine(root,"MAA");
            if (PrivateAppPath(folder)==null) return null;
            return ChangeRuntime(folder,folder,digest);
        }
    }
}
