// SPDX-License-Identifier: CC0-1.0
using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace AASharp;

internal static partial class Cli
{
    const string MuMuDownload = "https://mumu.nie.netease.com/api/dl/win?channel=cn_top";
    const string OfficialDownload = "https://ak.hypergryph.com/downloads/android_lastest";
    const long MaxGameBytes = uint.MaxValue;
    const long MaxInstallerBytes = 256L << 20;

    // Both public endpoints redirect. Validate every hop before sending a
    // request. In particular, never follow a Location header to a local host.
    static bool AllowedDistribution(Uri uri, bool game, bool final)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
            uri.UserInfo != "" || uri.Fragment != "") return false;
        if (!final && uri.AbsoluteUri == (game ? OfficialDownload : MuMuDownload)) return true;
        if (!game) return uri.IdnHost == "a11.gdl.netease.com" &&
            Regex.IsMatch(uri.AbsolutePath, @"\A/MuMu_[A-Za-z0-9_.-]+\.exe\z");
        if (!final && uri.IdnHost == "launcher.hypergryph.com")
            return uri.AbsolutePath == "/game/latest/GzD1CpaWgmSq1wew/1/1";
        return uri.IdnHost == "ak.hycdn.cn" && Regex.IsMatch(uri.AbsolutePath,
            @"\A/GzD1CpaWgmSq1wew/[\d.]+/package/1/1/Android/[A-Za-z0-9_.-]+/arknights-hg-\d+\.apk\z");
    }

    static void RemoveDownloaded(string file)
    {
        try { if (IsRegularLocal(file)) File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static string DownloadDistribution(bool game)
    {
        var folder = Path.Combine(LocalPrograms, "AASharp", "downloads");
        Require(IsRegularLocal(folder), "下载目录无效，未获取安装包");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, Guid.NewGuid().ToString("N") + (game ? ".apk" : ".exe"));
        Uri url = new(game ? OfficialDownload : MuMuDownload);
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
        using var client = new HttpClient(handler) { Timeout=TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AASharp/0.3");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(game ? 45 : 5));
        for (int i=0; i<5 && AllowedDistribution(url, game, false); i++)
        {
            using var result = client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
            if ((int)result.StatusCode is 301 or 302 or 303 or 307 or 308 && result.Headers.Location is Uri redirect)
            {
                url = new Uri(url, redirect);
                continue;
            }
            long length = result.Content.Headers.ContentLength ?? -1;
            if (!AllowedDistribution(url, game, true) || (int)result.StatusCode != 200 || length < 65536 ||
                length > (game ? MaxGameBytes : MaxInstallerBytes) || result.Content.Headers.ContentEncoding.Any())
                throw new InvalidDataException("安装包来源或长度异常");
            if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < length + (128L << 20))
                throw new IOException("磁盘空间不足");
            using var input = result.Content.ReadAsStream(timeout.Token);
            string stage = path + ".partial";
            var output = new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            try
            {
                using (output)
                {
                    byte[] block = new byte[1024*1024];
                    while (true)
                    {
                        int n = input.ReadAsync(block.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
                        if (n == 0) break;
                        if ((length -= n) < 0) throw new InvalidDataException("安装包超过声明长度");
                        output.Write(block,0,n);
                    }
                    if (length != 0) throw new InvalidDataException("安装包下载不完整");
                }
                File.Move(stage, path);
                return path;
            }
            catch { RemoveDownloaded(stage); throw; }
        }
        throw new InvalidDataException("下载地址与官方来源不符，未继续跟随重定向");
    }

    static Obj ProvideMuMu()
    {
        Obj Manual(string code, string message)
        {
            var result=Problem(code,message,"emulator","install_mumu",true);
            result["official_url"]="https://mumu.163.com/";
            return result;
        }
        if (WindowsArch != "x64")
            return Manual("MUMU_PLATFORM_UNVERIFIED","未验证本机架构的模拟器安装包，请从官方渠道确认兼容性");
        string? path=null;
        bool launched=false;
        try
        {
            path=DownloadDistribution(false);
            using var guard=File.OpenRead(path);
            if (!EmulatorWindows.Trusted(path,false))
                return Manual("MUMU_SIGNATURE_INVALID","无法核验网易安装程序签名，未运行安装程序");
            if (EmulatorWindows.Managers().Length != 0)
                return Problem("TARGET_CHANGED","下载期间检测到已有 MuMu，未打开安装向导","emulator","resume");
            // Normal vendor wizard only. No silent flags, administrator verbs,
            // modification of host restrictions or unattended acceptance of terms.
            using var installer = Process.Start(new ProcessStartInfo(path) {
                WorkingDirectory=Path.GetDirectoryName(path)!, UseShellExecute=true
            });
            launched=true;
            var result=Manual("MUMU_SETUP_REQUIRED","请完成网易安装向导中的许可或系统确认，完成后接续");
            result["installer"]=path;
            result["next_action"]="resume";
            return result;
        }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        { return Problem("CANCELLED","已取消安装，未重试","emulator","review_installation",true); }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or TaskCanceledException or CryptographicException)
        { return Manual("MUMU_DOWNLOAD_FAILED","未能下载并核验网易安装包，请检查网络、磁盘和官方渠道"); }
        finally { if (!launched && path!=null) RemoveDownloaded(path); }
    }

    static Obj ProvideGame(Obj device, string apk)
    {
        string client=Str(device,"client");
        Obj Manual(string code,string message)
        {
            var result=Problem(code,message,"game","install_from_official_store",true);
            result["client"]=client;
            result["official_url"]=client switch {
                "Official"=>"https://ak.hypergryph.com/",
                "Bilibili"=>"https://app.biligame.com/page/detail_share.html?id=101772",
                _=>"https://play.google.com/store/apps/details?id="+Str(device,"package")
            };
            return result;
        }
        if (!Flag(device,"ok") || Str(device,"game")!="missing" ||
            !EmulatorGames.TryGetValue(client,out var pkg) || pkg!=Str(device,"package"))
            return Problem("TARGET_CHANGED","未核实目标或已有游戏，未发起安装","game");
        if (client!="Official" || Str(device,"provider")!="mumu")
            return Manual("OFFICIAL_STORE_REQUIRED","请在选定实例中从对应发行方官方渠道安装游戏，完成后接续");
        bool own = apk.Length==0;
        try
        {
            if (own) apk=DownloadDistribution(true);
            if (!IsRegularLocal(apk) || !EmulatorWindows.LocalFile(apk) ||
                !Path.GetExtension(apk).Equals(".apk",StringComparison.OrdinalIgnoreCase))
                return Manual("APK_UNVERIFIED","无法核实本地 APK，未安装");
            // Deny replacement while validating and through the manager's final read.
            using var file=File.OpenRead(apk);
            OfficialApk.Verify(file,pkg);
            return InstallGame(device,apk);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        { return Manual("GAME_DOWNLOAD_FAILED","无法从鹰角官方入口获取安装包，请检查网络并核对官方渠道"); }
        catch (Exception e) when (e is InvalidDataException or IOException or CryptographicException or
            ArgumentException or OverflowException or IndexOutOfRangeException or NotSupportedException)
        { return Manual("APK_UNVERIFIED","下载未完成，或无法核实 APK 的内容、签名及官服包名，未安装"); }
        finally
        {
            if (own && apk!="") RemoveDownloaded(apk);
        }
    }

    // Deliberately narrow Android v2 verifier: single pinned signer, SHA-256
    // with RSA, non-ZIP64 and no ZIP comment. Unsupported future formats fail
    // closed. https://source.android.com/docs/security/features/apksigning/v2
    static class OfficialApk
    {
        // X.509 SHA-256 from the publisher's Android 80.0.0 release (arknights-hg-2801).
        const string CertificateSha256="0c19c23babe855598f7424c180d930a231782f87b626bb3d55ca7335e13720af";
        static void Check(bool condition)
        {
            if (!condition) throw new InvalidDataException("无法核实官方安装包");
        }

        static int I32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt32LittleEndian(bytes);
        static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
        static long I64(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadInt64LittleEndian(bytes);
        static ReadOnlySpan<byte> Part(ref ReadOnlySpan<byte> data)
        {
            int size=I32(data);
            var body=data.Slice(4,size);
            data=data[(4+size)..];
            return body;
        }
        static ReadOnlySpan<byte> Single(ReadOnlySpan<byte> data)
        {
            Check(I32(data)==data.Length-4);
            return data[4..];
        }

        internal static byte[] SignedDigest(ReadOnlySpan<byte> block)
        {
            Check(I64(block)==block.Length-8 && I64(block[^24..])==block.Length-8 &&
                block[^16..].SequenceEqual("APK Sig Block 42"u8));
            // Exactly one v2 block, one signer and one algorithm. Reject extra
            // unsigned blocks which could select a different signer on Android.
            Check(I64(block[8..])==block.Length-40 && U32(block[16..])==0x7109871a);
            var signer=Single(Single(block[20..^24]));
            var signed=Part(ref signer);
            var signature=Single(Part(ref signer));
            var publicKey=Single(signer);
            var fields=signed;
            var digest=Single(Part(ref fields));
            var der=Single(Part(ref fields));
            Check(U32(digest)==0x0103 && U32(signature)==0x0103 &&
                Convert.ToHexStringLower(SHA256.HashData(der))==CertificateSha256);
            using var cert=X509CertificateLoader.LoadCertificate(der);
            using var key=cert.GetRSAPublicKey() ?? throw new InvalidDataException();
            Check(key.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(publicKey) &&
                key.VerifyData(signed,Single(signature[4..]),HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
            var expected=Single(digest[4..]);
            Check(expected.Length==32);
            return expected.ToArray();
        }

        internal static byte[] Digest(Stream file, long start, long central, byte[] end)
        {
            const int chunk = 1 << 20;
            long directorySize = file.Length - end.Length - central;
            int parts = checked((int)((start+chunk-1)/chunk + (directorySize+chunk-1)/chunk + 1));
            byte[] digests = new byte[5+parts*32], buffer=new byte[5+chunk];
            digests[0]=0x5a;
            BinaryPrimitives.WriteInt32LittleEndian(digests.AsSpan(1),parts);
            buffer[0]=0xa5;
            int pos=5;
            void Add(Stream input, long length)
            {
                while (length>0)
                {
                    int n=(int)Math.Min(length,chunk);
                    BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(1),n);
                    input.ReadExactly(buffer,5,n);
                    SHA256.HashData(buffer.AsSpan(0,5+n),digests.AsSpan(pos,32));
                    length-=n;
                    pos+=32;
                }
            }
            file.Position=0;
            Add(file,start);
            file.Position=central;
            Add(file,directorySize);
            BinaryPrimitives.WriteUInt32LittleEndian(end.AsSpan(16),checked((uint)start));
            using var modified=new MemoryStream(end);
            Add(modified,end.Length);
            return SHA256.HashData(digests);
        }

        // Read the package attribute on the root element, not an unrelated
        // reference to the package somewhere in the Android string pool.
        internal static void Manifest(byte[] xml,string package)
        {
            Check(U16(xml)==3 && U16(xml.AsSpan(2))==8 && I32(xml.AsSpan(4))==xml.Length);
            int pool=8;
            Check(U16(xml.AsSpan(pool))==1 && U16(xml.AsSpan(pool+2))==28 &&
                (I32(xml.AsSpan(pool+16))&0x100)==0);
            int first=checked(pool+I32(xml.AsSpan(pool+20)));
            int count=I32(xml.AsSpan(pool+8));
            int at=checked(pool+I32(xml.AsSpan(pool+4)));
            int poolEnd=at;
            string Text(int index)
            {
                Check(index>=0 && index<count);
                int offset=checked(first+I32(xml.AsSpan(checked(pool+28+index*4))));
                int length=U16(xml.AsSpan(offset));
                Check(length<1024 && offset+2+length*2<=poolEnd);
                return Encoding.Unicode.GetString(xml,offset+2,length*2);
            }
            while (at<xml.Length)
            {
                int size=I32(xml.AsSpan(at+4));
                Check(size>=8 && size<=xml.Length-at);
                if (U16(xml.AsSpan(at))==0x102)
                {
                    int header=at+U16(xml.AsSpan(at+2));
                    Check(Text(I32(xml.AsSpan(header+4)))=="manifest" && U16(xml.AsSpan(header+10))==20);
                    int offset=header+U16(xml.AsSpan(header+8));
                    int attrs=U16(xml.AsSpan(header+12));
                    Check(offset+20*attrs<=at+size);
                    int matches=0;
                    for (int i=0;i<attrs;i++,offset+=20)
                    {
                        if (I32(xml.AsSpan(offset))!=-1 || Text(I32(xml.AsSpan(offset+4)))!="package") continue;
                        Check(xml[offset+15]==3 && Text(I32(xml.AsSpan(offset+16)))==package);
                        matches++;
                    }
                    Check(matches==1);
                    return;
                }
                at+=size;
            }
            throw new InvalidDataException();
        }

        internal static void Verify(Stream file,string package)
        {
            Check(package=="com.hypergryph.arknights" && file.Length is > 65536 and <=MaxGameBytes);
            byte[] end=new byte[22];
            file.Position=file.Length-end.Length;
            file.ReadExactly(end);
            long central=U32(end.AsSpan(16));
            Check(U32(end)==0x06054b50 && U16(end.AsSpan(20))==0 &&
                central+U32(end.AsSpan(12))==file.Length-end.Length && central>=24);
            file.Position=central-24;
            byte[] footer=new byte[24];
            file.ReadExactly(footer);
            long size=checked(I64(footer)+8);
            Check(size is >40 and <=1048576 && size<central);
            file.Position=central-size;
            byte[] block=new byte[(int)size];
            file.ReadExactly(block);
            var expected=SignedDigest(block);
            Check(CryptographicOperations.FixedTimeEquals(expected,Digest(file,central-size,central,end)));
            file.Position=0;
            using var zip=new ZipArchive(file,ZipArchiveMode.Read,true);
            var manifests=zip.Entries.Where(e=>e.FullName=="AndroidManifest.xml").Take(2).ToArray();
            Check(manifests.Length==1 && manifests[0].Length is >=64 and <=1024*1024);
            using var input=manifests[0].Open();
            byte[] xml=new byte[(int)manifests[0].Length];
            input.ReadExactly(xml);
            Check(input.ReadByte()==-1);
            Manifest(xml,package);
        }
    }
}
