// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    enum MaaStep { Connecting, Downloading, Copying, Verifying, Extracting, Installing, Saved }

    sealed record MaaProgress(MaaStep Step,long Bytes,long Total,long Reused,bool Cached)
    {
        public int Percent=>(int)(100*Bytes/Total);
        public bool CanPause=>Cached && Step is MaaStep.Connecting or MaaStep.Downloading;
        public static string Size(long bytes)=>bytes<1024 ? $"{bytes} B" : bytes<1024*1024
            ? FormattableString.Invariant($"{bytes/1024.0:0.#} KiB")
            : FormattableString.Invariant($"{bytes/1048576.0:0.#} MiB");
        public string Amount=>$"{Size(Bytes)} / {Size(Total)}";

        public static MaaProgress? Saved(string dest)
        {
            if (WindowsArch=="" || !IsRegularLocal(dest) || Path.Exists(dest)) return null;
            var asset=MaaAsset(WindowsArch);
            try
            {
                var bytes=MaaCache.SavedBytes(Path.GetDirectoryName(dest)!,asset);
                return bytes is >0 ? new(MaaStep.Saved,bytes.Value,asset.Size,bytes.Value,true) : null;
            }
            catch (IOException) { return null; } // A concurrent write can be in flight.
        }
    }

    // A cache is a disposable copy of a pinned official archive, never an input
    // supplied by the user. The installation claim serializes all writers.
    static class MaaCache
    {
        const string Format="AA# MAA transfer 1";
        sealed record Owner(string Format,string Root,string Id,string Pin,long Size,string File,string Record);
        static string Record(string root)=>Path.Combine(root,".maa-download-v1.json");
        static string Part(string root,string id)=>Path.Combine(root,".maa-"+id+".part");
        static string Location(string root)=>Convert.ToHexStringLower(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant())));

        // File names alone do not authorize modifying an existing file. Bind
        // both handles to the original receipt and reject links/replacements.
        static string? Stamp(FileStream stream)
        {
            if (!GetFileInformationByHandle(stream.SafeFileHandle,out var i) ||
                i.Links!=1 || (i.Attributes & (uint)FileAttributes.ReparsePoint)!=0 ||
                (i.IndexHigh==0 && i.IndexLow==0)) return null;
            return $"{i.Volume:x8}-{i.IndexHigh:x8}{i.IndexLow:x8}-{i.Created.dwHighDateTime:x8}{i.Created.dwLowDateTime:x8}";
        }

        static Owner? ReadOwner(string root)
        {
            string path=Record(root);
            if (!IsRegularLocal(path) || !File.Exists(path)) return null;
            using var file=File.OpenRead(path);
            if (file.Length is <1 or >2048) return null;
            Owner? owner;
            try { owner=JsonSerializer.Deserialize<Owner>(file,new JsonSerializerOptions {AllowDuplicateProperties=false}); }
            catch (JsonException) { return null; }
            if (owner is not {Format:Format,Size:>0,File.Length:42,Record.Length:42} || owner.Root!=Location(root) ||
                owner.Record!=Stamp(file) || !Guid.TryParseExact(owner.Id,"N",out _) ||
                !Regex.IsMatch(owner.Pin??"",@"\A[0-9a-f]{64}\z")) return null;
            return owner;
        }

        static FileStream? Existing(string root,Owner owner,bool write)
        {
            string path=Part(root,owner.Id);
            if (!IsRegularLocal(path) || !File.Exists(path)) return null;
            var file=File.Open(path,FileMode.Open,write ? FileAccess.ReadWrite : FileAccess.Read,
                write ? FileShare.Read : FileShare.ReadWrite|FileShare.Delete);
            try
            {
                if (Stamp(file)==owner.File && file.Length<=owner.Size) return file;
            }
            catch { file.Dispose(); throw; }
            file.Dispose();
            return null;
        }

        public static FileStream? Acquire(string root,(long Size,string Hash) asset)
        {
            string record=Record(root);
            if (!IsRegularLocal(record)) return null;
            if (Path.Exists(record))
            {
                var owner=ReadOwner(root);
                return owner!=null && owner.Pin==asset.Hash && owner.Size==asset.Size ? Existing(root,owner,true) : null;
            }
            string id=Guid.NewGuid().ToString("N"),path=Part(root,id);
            var file=File.Open(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read);
            bool keep=false,created=false;
            try
            {
                if (Stamp(file) is not {} stamp) return null;
                using (var receipt=File.Open(record,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    created=true;
                    if (Stamp(receipt) is not {} proof) return null;
                    JsonSerializer.Serialize(receipt,new Owner(Format,Location(root),id,asset.Hash,asset.Size,stamp,proof));
                    receipt.Flush(true);
                }
                keep=true;
                return file;
            }
            finally
            {
                if (!keep)
                {
                    file.Dispose();
                    if (created) File.Delete(record);
                    File.Delete(path);
                }
            }
        }

        public static long? SavedBytes(string root,(long Size,string Hash) asset)
        {
            var owner=ReadOwner(root);
            if (owner==null || owner.Pin!=asset.Hash || owner.Size!=asset.Size) return null;
            using var file=Existing(root,owner,false);
            return file?.Length;
        }

        // Caller owns the installation claim or the uninstall gate. Never
        // enumerate downloads, remove a foreign file or follow an old location.
        public static bool Remove(string root)
        {
            try
            {
                string record=Record(root);
                if (!Path.Exists(record)) return true;
                if (ReadOwner(root) is not {} owner) return false;
                string path=Part(root,owner.Id);
                if (Path.Exists(path))
                {
                    using (var file=Existing(root,owner,true))
                        if (file==null) return false;
                    File.Delete(path);
                }
                File.Delete(record);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { return false; }
        }
    }
}
