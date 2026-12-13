// SPDX-License-Identifier: CC0-1.0
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    const string SupportedMaa = "v6.23.4";
    const string PreviousMaa = "v6.23.3";
    const string MaaReleaseRoot = "https://github.com/MaaAssistantArknights/MaaAssistantArknights/releases/download";
    static readonly string[] RequiredMaaFiles = ["MAA.exe", "MAA.dll", "MaaCore.dll", "MAA.runtimeconfig.json", "resource/tasks/tasks.json"];
    static string WindowsArch => RuntimeInformation.OSArchitecture switch { Architecture.X64 => "x64", Architecture.Arm64 => "arm64", _ => "" };
    static string MaaZipName(string arch)=>$"MAA-{SupportedMaa}-win-{arch}.zip";

    // Only the current full package is offered to a new installation. Keep
    // the previous pins to verify installations already owned by AA#.
    static (long Size,string Hash) MaaAsset(string arch,string version=SupportedMaa) => (version,arch) switch
    {
        (SupportedMaa,"x64") => (295663568, "00089f458e63ec3da139e4d651bef0b8492c5315e0d2f6f742fa49a6cef5007f"),
        (SupportedMaa,"arm64") => (291035052, "ca613aff9f874fca3d5833593bdf9cb4b4759e49d05490da205e066571eee9ae"),
        (PreviousMaa,"x64") => (295536298, "6ca71bc60b54b09a4a6b59246ce71c2ae07bf40cf67f4e8bf78599192ad2643a"),
        (PreviousMaa,"arm64") => (290900107, "e9a38e1acaa2ab987bd094f9a10eec242c50f60ea8c742e46701445f583d6310"),
        _ => throw new PlatformNotSupportedException("当前架构没有验证过的官方 MAA 安装包")
    };

    static void CopyVerified(Stream source, Stream target, long size, string sha256, CancellationToken token = default,
        Action<long>? copied=null)
    {
        byte[] buffer = new byte[1024 * 1024];
        long remaining = size;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while (true)
        {
            int read = source.ReadAsync(buffer.AsMemory(), token).AsTask().GetAwaiter().GetResult();
            if (read == 0) break;
            remaining -= read;
            if (remaining < 0) throw new InvalidDataException("安装包长度超出预期");
            hash.AppendData(buffer,0,read);
            target.Write(buffer,0,read);
            copied?.Invoke(size-remaining);
        }
        if (remaining != 0) throw new InvalidDataException("安装包下载不完整");
        if (!Convert.ToHexStringLower(hash.GetHashAndReset()).Equals(sha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("安装包 SHA-256 不匹配");
    }

    static void DownloadVerified(Uri url, Stream target, long size, string sha256)
    {
        Require(url.Scheme == Uri.UriSchemeHttps && size > 0, "安装包地址或长度无效");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AASharp/0.3");
        using var response = client.GetAsync(url,HttpCompletionOption.ResponseHeadersRead,timeout.Token).GetAwaiter().GetResult();
        response.EnsureSuccessStatusCode();
        Require(response.RequestMessage?.RequestUri?.Scheme == Uri.UriSchemeHttps, "拒绝非 HTTPS 安装包");
        if (response.Content.Headers.ContentLength is long actual && actual != size)
            throw new InvalidDataException("安装包长度与已验证版本不符");
        using var source = response.Content.ReadAsStream(timeout.Token);
        CopyVerified(source,target,size,sha256,timeout.Token);
    }

    static bool CompleteMaa(string folder) => RequiredMaaFiles.All(name =>
    {
        var file = new FileInfo(Path.Combine(folder,name));
        return file.Exists && file.Length > 0 && IsRegularLocal(file.FullName);
    });

    static string[] UnpackMaa(Stream archive, string folder,Action<int,int>? report=null)
    {
        archive.Position = 0;
        using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen:true);
        if (!RequiredMaaFiles.All(n => zip.GetEntry(n) is {Length: > 0}))
            throw new InvalidDataException("缺少官方 MAA 组件");
        long expanded = zip.Entries.Sum(e => e.Length);
        if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace - 64 * 1024 * 1024 < expanded)
            throw new IOException("安装 MAA 的磁盘可用空间不足");
        var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))+Path.DirectorySeparatorChar;
        var outputs=new List<(ZipArchiveEntry Entry,string Path,bool Directory)>();
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName.Replace('\\','/');
            bool directory=name.EndsWith('/');
            if (!SafePrivateName(directory ? name[..^1] : name) || (!directory && !files.Add(name)) ||
                (directory && entry.Length!=0) ||
                ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 || (entry.ExternalAttributes & 0x400)!=0)
                throw new InvalidDataException("安装包包含不安全的路径");
            string path=Path.GetFullPath(Path.Combine(root,name));
            if (!path.StartsWith(root,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包不在暂存目录中");
            outputs.Add((entry,path,directory));
        }
        // Preflight every destination before the first write. Count completed
        // files only, without disclosing paths or directory entries to clients.
        int done=0;
        report?.Invoke(0,files.Count);
        foreach (var (entry,path,directory) in outputs)
        {
            Directory.CreateDirectory(directory ? path : Path.GetDirectoryName(path)!);
            if (directory) continue;
            entry.ExtractToFile(path,overwrite:false);
            report?.Invoke(++done,files.Count);
        }
        if (!CompleteMaa(folder)) throw new InvalidDataException("MAA 安装包缺少完整组件");
        return files.ToArray();
    }

    static Obj EnsureMaa(bool install) => EnsureMaa(install, null);
    static Obj EnsureMaa(bool install,string? archive) =>
        ProvisionPrivateMaa(Path.GetDirectoryName(PrivateMaaExe)!,install,archive);

    static FileStream? ClaimPrivateMaa(string root)
    {
        string file=Path.Combine(root,".maa-install.claim");
        try
        {
            // A concurrent setup must not download or extract a second copy. An
            // existing file is never opened, replaced or removed by this call.
            return new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        catch (IOException e) when ((e.HResult&0xffff) is 32 or 80 or 183) { return null; }
    }

    static void DownloadMaa(Stream copy,string arch,(long Size,string Hash) asset,HttpClient? transport,
        Action<VerifiedTransfer.Update> report,CancellationToken pause)
    {
        var source=new Uri($"{MaaReleaseRoot}/{SupportedMaa}/{MaaZipName(arch)}");
        using var owned=transport==null ? new HttpClient(new HttpClientHandler {UseCookies=false})
            {Timeout=Timeout.InfiniteTimeSpan} : null;
        owned?.DefaultRequestHeaders.UserAgent.ParseAdd("AASharp/0.3");
        VerifiedTransfer.FetchAsync(transport ?? owned!,source,copy,asset.Size,asset.Hash,
            TimeSpan.FromSeconds(90),report,cancellationToken:pause).GetAwaiter().GetResult();
    }

    static Obj ProvisionPrivateMaa(string dest,bool install,string? archive,HttpClient? transport=null,
        Action<MaaProgress>? report=null,CancellationToken pause=default)
    {
        try
        {
            var existing = InspectPrivateMaa(dest);
            if (!install || !Flag(existing,"ok")) return existing;
            string root = Path.GetDirectoryName(dest)!;
            if (Str(existing,"state") != "missing")
            {
                using var guard=FileLock(Path.Combine(root,"install.lock"));
                string digest=InstalledDigest(dest);
                if (digest=="") return existing;
                Require(PrivateAppPath(dest)!=null,"MAA 安装目录发生变化");
                using var repair=ChangeRuntime(dest,dest,digest);
                repair?.Commit();
                existing["auto_load"]=true;
                return existing;
            }

            string arch = WindowsArch;
            if (arch == "") return InstallFailure("UNSUPPORTED_ARCH", "当前架构没有验证过的 MAA 完整包");
            var asset = MaaAsset(arch);
            Require(IsRegularLocal(dest), "MAA 安装目录包含目录链接或无效路径");
            if (Path.Exists(dest)) return InstallFailure("MAA_DESTINATION_OCCUPIED", "MAA 目标已被占用，已保留原目录");
            Directory.CreateDirectory(root);
            using var claim=ClaimPrivateMaa(root);
            if (claim==null) return InstallFailure("MAA_INSTALL_BUSY","AA# 安装的 MAA 已有安装请求，未重复下载");
            string pointer=Path.Combine(root,"current.json");
            string? prior=File.Exists(pointer) ? BinaryHash(pointer) : null;
            var stage = Directory.CreateDirectory(Path.Combine(root,".maa-stage-" + Guid.NewGuid().ToString("N")));
            try
            {
                string folder = Path.Combine(stage.FullName,"app");
                // An explicit offline request must never silently use the network.
                bool local=archive!=null;
                long reused=0;
                bool cached=false;
                using var progress=MaaTransferView.Start(root);
                void Show(MaaStep step,long bytes,int files=0,int fileCount=0)
                {
                    var item=new MaaProgress(step,bytes,asset.Size,reused,cached,files,fileCount);
                    progress?.Publish(item);
                    report?.Invoke(item);
                }
                // A foreign or unrecognized cache stays untouched. In that case
                // keep the previous one-shot staging behavior for this download.
                var cache=local ? null : MaaCache.Acquire(root,asset);
                cached=cache!=null;
                using (var copy = cache ??
                    new FileStream(Path.Combine(stage.FullName,"release.zip"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    if (new DriveInfo(Path.GetPathRoot(dest)!).AvailableFreeSpace < asset.Size-copy.Length)
                        return InstallFailure("INSUFFICIENT_SPACE", "下载 MAA 的磁盘空间不足");
                    if (local)
                    {
                        Show(MaaStep.Copying,0);
                        if (!IsRegularLocal(archive!))
                            return InstallFailure("MAA_INVALID_PACKAGE","需要本地 MAA 官方完整 ZIP 的绝对路径");
                        using var input = File.OpenRead(archive!);
                        if (input.Length!=asset.Size)
                            return InstallFailure("MAA_INVALID_PACKAGE",$"请提供官方完整包 {MaaZipName(arch)}");
                        CopyVerified(input,copy,asset.Size,asset.Hash,copied:bytes=>Show(MaaStep.Copying,bytes));
                    }
                    else
                    {
                        void OnTransfer(VerifiedTransfer.Update update)
                        {
                            reused=update.Reused;
                            if (update.Stage!=VerifiedTransfer.Phase.Verified)
                                Show(update.Stage switch {
                                    VerifiedTransfer.Phase.Connecting=>MaaStep.Connecting,
                                    VerifiedTransfer.Phase.Downloading=>MaaStep.Downloading,
                                    _=>MaaStep.Verifying
                                },update.Bytes);
                        }
                        try { DownloadMaa(copy,arch,asset,transport,OnTransfer,pause); }
                        catch (TimeoutException)
                        { return InstallFailure("MAA_DOWNLOAD_TIMEOUT","MAA 下载连续 90 秒没有进展。请检查网络连接。"); }
                        pause.ThrowIfCancellationRequested();
                    }
                    var files=UnpackMaa(copy,folder,(done,count)=>Show(MaaStep.Extracting,asset.Size,done,count));
                    Show(MaaStep.Installing,asset.Size,0,files.Length);
                    var info=FileVersionInfo.GetVersionInfo(Path.Combine(folder,"MAA.exe"));
                    if (info.ProductName!="MAA" || "v"+(info.ProductVersion??"").Split('+')[0].TrimStart('v')!=SupportedMaa)
                        throw new InvalidDataException("MAA 版本与官方校验包不符");
                    RecordPrivateMaa(folder,dest,files,done=>Show(MaaStep.Installing,asset.Size,done,files.Length));
                    Show(MaaStep.Installing,asset.Size);
                }
                // Never import settings or adopt a directory which appeared during extraction.
                using var gate=FileLock(Path.Combine(root,"install.lock"));
                var current = InspectPrivateMaa(dest);
                if (Str(current,"state") != "missing" || !Flag(current,"ok") || Path.Exists(dest) ||
                    prior!=(File.Exists(pointer) ? BinaryHash(pointer) : null))
                    return InstallFailure("MAA_TARGET_CHANGED","已有 MAA 或登记发生变化，保留现场并重新盘点");
                string digest=InstalledDigest(dest);
                if (digest.Length>0)
                {
                    using var setup=ChangeRuntime(folder,dest,digest);
                    setup?.Commit();
                }
                for (int attempt = 0;; attempt++)
                {
                    try { Directory.Move(folder,dest); break; }
                    catch (IOException e) when (attempt < 3 && (e.HResult & 0xffff) is 32 or 33 && !Path.Exists(dest))
                    { Thread.Sleep(150 << attempt); }
                }
                var result = InspectPrivateMaa(dest);
                if (Flag(result,"registered"))
                {
                    result["state"]="installed";
                    MaaCache.Remove(root);
                }
                return result;
            }
            finally
            {
                try { stage.Delete(true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Do not obscure the original outcome. */ }
            }
        }
        catch (Exception e) when (AccessDenied(e)) { return PermissionDenied("maa"); }
        catch (Exception ex) when (ex is HttpRequestException or HttpIOException or EndOfStreamException)
        { return InstallFailure("MAA_DOWNLOAD_FAILED", "未能下载完整的 MAA。请检查网络后继续，或使用官方完整 ZIP。"); }
        catch (OperationCanceledException) when (pause.IsCancellationRequested)
        { return Problem("MAA_DOWNLOAD_PAUSED","已暂停下载。下次打开 AA# 时可以继续。","maa","resume",true); }
        catch (OperationCanceledException) { return InstallFailure("MAA_DOWNLOAD_TIMEOUT", "官方 MAA 下载超时"); }
        catch (InvalidDataException e) { return InstallFailure("MAA_INVALID_PACKAGE", e.Message); }
        catch (Exception e) when (e is IOException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return InstallFailure("MAA_CHECK_FAILED", e.Message); }
    }
}
