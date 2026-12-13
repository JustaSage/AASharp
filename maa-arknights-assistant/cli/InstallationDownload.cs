// SPDX-License-Identifier: CC0-1.0
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    enum MaaStep { Connecting, Downloading, Copying, Verifying, Extracting, Installing, Saved }

    sealed record MaaProgress(MaaStep Step,long Bytes,long Total,long Reused,bool Cached,int Files=0,int FileCount=0)
    {
        public int Percent=>(int)(100*Bytes/Total);
        public int StagePercent=>FileCount>0 ? (int)(100L*Files/FileCount) : Percent;
        public bool CanPause=>Cached && Step is MaaStep.Connecting or MaaStep.Downloading;
        public static string Size(long bytes)=>bytes<1024 ? $"{bytes} B" : bytes<1024*1024
            ? FormattableString.Invariant($"{bytes/1024.0:0.#} KiB")
            : FormattableString.Invariant($"{bytes/1048576.0:0.#} MiB");
        public string Amount=>$"{Size(Bytes)} / {Size(Total)}";

        public string Heading(bool zh)=>Step switch {
            MaaStep.Connecting=>zh ? "正在连接下载源" : "Connecting to the download server",
            MaaStep.Downloading=>zh ? "正在下载 MAA" : "Downloading MAA",
            MaaStep.Copying=>zh ? "正在读取并核对本地 MAA 安装包" : "Checking the local MAA package",
            MaaStep.Verifying=>zh ? "正在校验 MAA 安装包" : "Verifying the MAA package",
            MaaStep.Extracting=>zh ? "正在解压 MAA" : "Extracting MAA",
            MaaStep.Installing when FileCount>0=>zh ? "正在核对 MAA 文件" : "Checking extracted MAA files",
            MaaStep.Installing=>zh ? "正在完成安装" : "Finishing setup",
            _=>zh ? "MAA 下载已保存" : "MAA download saved"
        };

        public string Detail(bool zh)=>FileCount>0 ? $"{Files} / {FileCount} "+(zh ? "个文件" : "files") :
            Amount+(Reused==0 || Step==MaaStep.Saved ? "" :
            zh ? $"，沿用已下载的 {Size(Reused)}" : $" · {Size(Reused)} reused");

        public string Summary(bool zh)
        {
            string title=Heading(zh);
            if (FileCount>0) return $"{title} · {StagePercent}% · {Detail(zh)}";
            if (Step is MaaStep.Extracting or MaaStep.Installing or MaaStep.Verifying) return title;
            return $"{title} · {Percent}% · {Detail(zh)}";
        }

        public Obj Payload()
        {
            var data=new Obj {
                ["phase"]=Step.ToString().ToLowerInvariant(),["bytes"]=Bytes,["total_bytes"]=Total,
                ["percent"]=Percent,["reused_bytes"]=Reused,["can_resume"]=Step==MaaStep.Saved
            };
            if (FileCount>0)
            {
                data["files_done"]=Files;
                data["total_files"]=FileCount;
                data["file_percent"]=StagePercent;
            }
            return data;
        }

        public static MaaProgress? Saved(string dest)
        {
            if (WindowsArch=="" || !IsRegularLocal(dest) || Path.Exists(dest)) return null;
            var asset=MaaAsset(WindowsArch);
            try
            {
                var bytes=MaaCache.SavedBytes(Path.GetDirectoryName(dest)!,asset);
                return bytes is >0 ? new(MaaStep.Saved,bytes.Value,asset.Size,0,true) : null;
            }
            catch (IOException) { return null; } // A concurrent write can be in flight.
        }
    }

    // Ephemeral, read-only telemetry for other clients in this Windows session.
    // The existing on-disk claim is still the sole arbiter of installation.
    // Nothing in this channel authorizes a write, resume, launch or ready state.
    sealed class MaaTransferView : IDisposable
    {
        const int PayloadSize=40;
        const int Length=PayloadSize+32;
        readonly MemoryMappedFile map;
        readonly MemoryMappedViewAccessor view;
        readonly byte[] frame=new byte[Length];
        long next;
        MaaStep? last;

        static string Name(string root)=>@"Local\AASharp.MAA.2."+Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(Path.GetFullPath(root).ToUpperInvariant()+"|"+MaaAsset(WindowsArch).Hash)));

        public static MaaTransferView? Start(string root)
        {
            try { return new(root); }
            // A reader can hold the previous mapping for a short time after
            // its publisher exits. Never replace it or fail a new installation.
            catch (IOException ex) when ((ex.HResult & 0xffff) is 80 or 183) { return null; }
        }

        public MaaTransferView(string root)
        {
            map=MemoryMappedFile.CreateNew(Name(root),Length,MemoryMappedFileAccess.ReadWrite);
            try { view=map.CreateViewAccessor(0,Length,MemoryMappedFileAccess.Write); }
            catch { map.Dispose(); throw; }
        }

        public void Publish(MaaProgress item)
        {
            long now=Environment.TickCount64;
            bool end=item.FileCount>0 ? item.Files==item.FileCount : item.Bytes==item.Total;
            if (item.Step==last && now<next && !end) return;
            next=now+200;
            last=item.Step;
            BinaryPrimitives.WriteInt32LittleEndian(frame,(int)item.Step);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4),item.Cached ? 1 : 0);
            BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(8),item.Bytes);
            BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(16),item.Total);
            BinaryPrimitives.WriteInt64LittleEndian(frame.AsSpan(24),item.Reused);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(32),item.Files);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(36),item.FileCount);
            // A racing reader can discard a torn frame. This checksum is not
            // an authentication mechanism and conveys no installation result.
            SHA256.HashData(frame.AsSpan(0,PayloadSize),frame.AsSpan(PayloadSize));
            view.WriteArray(0,frame,0,Length);
        }

        public static MaaProgress? Read(string root)
        {
            string claim=Path.Combine(root,".maa-install.claim");
            if (WindowsArch=="" || !IsRegularLocal(claim) || !File.Exists(claim)) return null;
            try
            {
                using var map=MemoryMappedFile.OpenExisting(Name(root),MemoryMappedFileRights.Read);
                using var view=map.CreateViewAccessor(0,Length,MemoryMappedFileAccess.Read);
                byte[] frame=new byte[Length];
                for (int attempt=0;attempt<3;attempt++)
                {
                    if (view.ReadArray(0,frame,0,Length)!=Length ||
                        !SHA256.HashData(frame.AsSpan(0,PayloadSize)).AsSpan().SequenceEqual(frame.AsSpan(PayloadSize))) continue;
                    var step=(MaaStep)BinaryPrimitives.ReadInt32LittleEndian(frame);
                    int cache=BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(4));
                    long bytes=BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(8));
                    long total=BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(16));
                    long reused=BinaryPrimitives.ReadInt64LittleEndian(frame.AsSpan(24));
                    int files=BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(32));
                    int count=BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(36));
                    if (cache is not (0 or 1) || total!=MaaAsset(WindowsArch).Size ||
                        bytes<0 || bytes>total || reused<0 || reused>bytes || (cache==0 && reused!=0) ||
                        files<0 || files>count || (count>0 && step is not (MaaStep.Extracting or MaaStep.Installing)) ||
                        !Enum.IsDefined(step) || step==MaaStep.Saved || (step==MaaStep.Copying && cache!=0) ||
                        (step is MaaStep.Verifying or MaaStep.Extracting or MaaStep.Installing && bytes!=total))
                        return null;
                    return new(step,bytes,total,reused,cache!=0,files,count);
                }
            }
            catch (IOException) { /* The installer may already have exited. */ }
            return null;
        }

        public void Dispose()
        {
            view.Dispose();
            map.Dispose();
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
