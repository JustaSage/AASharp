// SPDX-License-Identifier: CC0-1.0
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    [DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=CharSet.Unicode,ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool LinkTestFile(string newName,string existingName,IntPtr reserved);

    sealed class Replies(Func<HttpRequestMessage,HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var response=respond(request);
            response.RequestMessage=request;
            return Task.FromResult(response);
        }
    }

    static void CheckMaaTransfers(string home)
    {
        var asset=MaaAsset(WindowsArch);
        string root=Path.Combine(home,"resume"),dest=Path.Combine(root,"MAA");
        var prefix="a small part of a test file"u8.ToArray();
        int requests=0;
        Obj Attempt(long expected,Func<HttpResponseMessage> respond)
        {
            using var client=new HttpClient(new Replies(request=>{
                ++requests;
                var range=request.Headers.Range?.Ranges.Single();
                Require(expected==0 ? range==null : range?.From==expected && range.To==asset.Size-1,"range");
                Require(request.RequestUri!.AbsoluteUri==$"{MaaReleaseRoot}/{SupportedMaa}/MAA-{SupportedMaa}-win-{WindowsArch}.zip");
                Require(ClaimPrivateMaa(root)==null,"duplicate installer must wait");
                return respond();
            }));
            int before=requests;
            var result=ProvisionPrivateMaa(dest,true,null,client);
            Require(!Flag(result,"ok") && requests==before+1 && !Path.Exists(dest),result.ToJsonString());
            Require(!File.Exists(Path.Combine(root,".maa-install.claim")) && !Directory.EnumerateDirectories(root,".maa-stage-*").Any());
            return result;
        }
        HttpResponseMessage Lost(long start)
        {
            var data=new ByteArrayContent(prefix);
            data.Headers.ContentLength=asset.Size-start;
            if (start!=0) data.Headers.ContentRange=new ContentRangeHeaderValue(start,asset.Size-1,asset.Size);
            return new(start==0 ? HttpStatusCode.OK : HttpStatusCode.PartialContent){Content=data};
        }
        Require(Str(Attempt(0,()=>Lost(0)),"code")=="MAA_DOWNLOAD_FAILED");
        long at=prefix.Length;
        string file=Directory.GetFiles(root,"*.part").Single();
        Require(MaaCache.SavedBytes(root,asset)==at && File.ReadAllBytes(file).SequenceEqual(prefix));
        Require(Str(Attempt(at,()=>Lost(at+1)),"code")=="MAA_INVALID_PACKAGE");
        Require(Str(Attempt(at,()=>new(HttpStatusCode.ServiceUnavailable)),"code")=="MAA_DOWNLOAD_FAILED");
        Require(Str(Attempt(at,()=>throw new UnauthorizedAccessException("local details")),"code")=="PERMISSION_DENIED");
        Require(MaaCache.SavedBytes(root,asset)==at);
        Require(Str(Attempt(at,()=>Lost(at)),"code")=="MAA_DOWNLOAD_FAILED");
        Require(MaaCache.SavedBytes(root,asset)==2*at && File.ReadAllBytes(file).SequenceEqual(prefix.Concat(prefix)));
        Require(MaaCache.SavedBytes(root,(asset.Size,new string('a',64)))==null);
        Require(MaaCache.SavedBytes(root,(asset.Size+1,asset.Hash))==null);
        string receipt=Directory.EnumerateFiles(root,"*.json").Single();
        string note=File.ReadAllText(receipt);
        Require(!note.Contains(root) && !note.Contains("https:") && !note.Contains("MAA.exe"));

        // Reusing the exact bytes in another directory does not transfer ownership.
        string other=Directory.CreateDirectory(Path.Combine(home,"foreign")).FullName;
        foreach (string input in new[]{receipt,file}) File.Copy(input,Path.Combine(other,Path.GetFileName(input)));
        Require(MaaCache.Acquire(other,asset)==null && !MaaCache.Remove(other) && Directory.GetFiles(other).Length==2);

        // Do not modify a partial file with an additional name.
        string second=Path.Combine(root,"second-name");
        Require(LinkTestFile(second,file,IntPtr.Zero),"hard link test requires a supported volume");
        Require(MaaCache.Acquire(root,asset)==null && !MaaCache.Remove(root) && File.Exists(second));
        File.Delete(second);
        Require(MaaCache.SavedBytes(root,asset)==2*at);
        string replacement=Path.Combine(root,"replacement");
        File.WriteAllText(replacement,"unrelated");
        File.Move(replacement,file,true);
        Require(MaaCache.Acquire(root,asset)==null && !MaaCache.Remove(root));
        Require(Str(Attempt(0,()=>Lost(0)),"code")=="MAA_DOWNLOAD_FAILED");
        Require(File.ReadAllText(file)=="unrelated" && File.ReadAllText(receipt)==note);
        string corrupt=Directory.CreateDirectory(Path.Combine(home,"invalid marker")).FullName;
        string bad=Path.Combine(corrupt,Path.GetFileName(receipt));
        File.WriteAllText(bad,"{");
        Require(MaaCache.Acquire(corrupt,asset)==null && !MaaCache.Remove(corrupt) && File.ReadAllText(bad)=="{");
        Console.WriteLine("Private MAA cache: two interruptions, ranges, denial, foreign files, hard links and replacement passed.");
    }

    // Opt in only. Seed a local prefix from the pinned archive. Allow the live
    // public origin to supply only the last 64 KiB. No credentials, no launch.
    sealed class TailProbe(long size) : DelegatingHandler(new HttpClientHandler {UseCookies=false})
    {
        public const int Count=65536;
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            var range=request.Headers.Range?.Ranges.Single();
            Require(++Requests==1 && range?.From==size-Count && range.To==size-1,"expected exactly one final range");
            var reply=await base.SendAsync(request,token);
            if (reply.StatusCode==HttpStatusCode.PartialContent && reply.Content.Headers.ContentLength==Count)
                return reply;
            reply.Dispose();
            throw new InvalidOperationException("Live probe requires a 64 KiB partial response.");
        }
    }

    static Obj ResumeOfficialArchive(string root,string dest,string archive,(long Size,string Hash) asset)
    {
        Directory.CreateDirectory(root);
        using (var source=File.OpenRead(archive))
        using (var prefix=MaaCache.Acquire(root,asset))
        {
            Require(prefix!=null);
            long left=asset.Size-TailProbe.Count;
            byte[] buffer=new byte[1024*1024];
            while (left>0)
            {
                int count=(int)Math.Min(left,buffer.Length);
                source.ReadExactly(buffer,0,count);
                prefix.Write(buffer,0,count);
                left-=count;
            }
        }
        Require(MaaCache.SavedBytes(root,asset)==asset.Size-TailProbe.Count);
        var probe=new TailProbe(asset.Size);
        using var client=new HttpClient(probe){Timeout=TimeSpan.FromSeconds(60)};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AASharp/0.3");
        var result=ProvisionPrivateMaa(dest,true,null,client);
        Require(Flag(result,"ok") && probe.Requests==1,result.ToJsonString());
        Require(!Directory.EnumerateFiles(root,".maa-*").Any(),"cache remained after installation");
        Console.WriteLine($"Resumed {asset.Size-TailProbe.Count} stored bytes with one {TailProbe.Count}-byte HTTPS response.");
        return result;
    }
}
