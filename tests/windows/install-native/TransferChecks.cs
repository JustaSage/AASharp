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
                var live=MaaTransferView.Read(root);
                Require(live is {Step:MaaStep.Connecting} && live.Bytes==expected && live.Reused==expected &&
                    live.Total==asset.Size,"missing live transfer");
                return respond();
            }));
            int before=requests;
            var result=ProvisionPrivateMaa(dest,true,null,client);
            Require(!Flag(result,"ok") && requests==before+1 && !Path.Exists(dest),result.ToJsonString());
            Require(!File.Exists(Path.Combine(root,".maa-install.claim")) && !Directory.EnumerateDirectories(root,".maa-stage-*").Any());
            Require(MaaTransferView.Read(root)==null);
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
        string paused=Path.Combine(home,"paused"),target=Path.Combine(paused,"MAA");
        var updates=new List<MaaProgress>();
        Require(MaaProgress.Saved(target)==null);
        for (int n=0;n<2;n++)
        {
            using var stop=new CancellationTokenSource();
            long offset=n*at;
            using var client=new HttpClient(new Replies(request=>{
                Require((request.Headers.Range?.Ranges.Single().From??0)==offset);
                return Lost(offset);
            }));
            updates.Clear();
            var result=ProvisionPrivateMaa(target,true,null,client,state=>{
                updates.Add(state);
                Require(state==MaaTransferView.Read(paused),"progress differs between UI and status");
                if (state.Step==MaaStep.Downloading) stop.Cancel();
            },stop.Token);
            Require(Str(result,"code")=="MAA_DOWNLOAD_PAUSED" && Str(result,"stage")=="maa" &&
                !Flag(result,"ok") && Flag(result,"requires_user") && !Path.Exists(target));
            Require(updates.Count==2 && updates[0].Step==MaaStep.Connecting && updates[0].Bytes==offset &&
                updates[1].Step==MaaStep.Downloading && updates[1].CanPause && updates[1].Reused==offset);
            Require(MaaProgress.Saved(target) is {Step:MaaStep.Saved,CanPause:false} saved &&
                saved.Bytes==offset+at && saved.Total==asset.Size && saved.Percent==0);
            Require(!File.Exists(Path.Combine(paused,".maa-install.claim")));
        }
        string invalid=Path.Combine(home,MaaZipName(WindowsArch));
        File.WriteAllBytes(invalid,prefix);
        using (var network=new HttpClient(new Replies(_=>throw new Exception("offline request used the network"))))
        {
            foreach (string badPath in new[]{"","  ","relative.zip"})
                Require(Str(ProvisionPrivateMaa(target,true,badPath,network),"code")=="MAA_INVALID_PACKAGE");
            updates.Clear();
            var result=ProvisionPrivateMaa(target,true,invalid,network,updates.Add);
            Require(Str(result,"code")=="MAA_INVALID_PACKAGE" && !Path.Exists(target) &&
                File.ReadAllBytes(invalid).SequenceEqual(prefix) && MaaProgress.Saved(target)?.Bytes==2*at &&
                updates.Single() is {Step:MaaStep.Copying,CanPause:false,Bytes:0},"wrong offline ZIP changed the cache");
        }
        Require(MaaCache.Remove(paused) && MaaProgress.Saved(target)==null);
        Console.WriteLine("Wrong offline ZIP left the selected file and saved download intact, without a network fallback.");
        Console.WriteLine("Pausing twice retained both prefixes and released the installation claim.");
        Console.WriteLine("Private MAA cache: two interruptions, ranges, denial, foreign files, hard links and replacement passed.");
    }

    static void CheckFileCounts(List<MaaProgress> updates)
    {
        int total=0;
        foreach (var step in new[]{MaaStep.Extracting,MaaStep.Installing})
        {
            var rows=updates.Where(x=>x.Step==step && x.FileCount>0).ToArray();
            if (total==0) total=rows[0].FileCount;
            Require(total>0 && rows[0].StagePercent==0 && rows[^1].StagePercent==100 &&
                rows.All(x=>x.FileCount==total && x.Percent==100 && !x.CanPause) &&
                rows.Select(x=>x.Files).SequenceEqual(Enumerable.Range(0,total+1)));
        }
        Console.WriteLine($"Extracted and verified exactly {total} files; both counters went from 0 to 100 percent.");
    }

    static Obj CheckLocalArchive(string root,string dest,string archive,(long Size,string Hash) asset)
    {
        Directory.CreateDirectory(root);
        using (var cache=MaaCache.Acquire(root,asset))
        {
            Require(cache!=null);
            cache.Write("previous interrupted download"u8);
        }
        using var network=new HttpClient(new Replies(_=>throw new Exception("unexpected HTTP for local ZIP")));
        var updates=new List<MaaProgress>();
        var result=ProvisionPrivateMaa(dest,true,archive,network,state=>{
            if (updates.Count==0 || updates[^1].Step!=state.Step ||
                (state.Bytes==state.Total && state.Files==state.FileCount))
                Require(MaaTransferView.Read(root)==state,"offline status");
            updates.Add(state);
        });
        Require(updates.Select(x=>x.Step).Distinct().SequenceEqual(new[]{MaaStep.Copying,MaaStep.Extracting,MaaStep.Installing})
            && updates.All(x=>x.Total==asset.Size && !x.Cached && !x.CanPause && x.Reused==0)
            && updates[0].Bytes==0 && updates[^1].Bytes==asset.Size &&
            updates.Select(x=>x.Bytes).SequenceEqual(updates.Select(x=>x.Bytes).Order()));
        Require(!Directory.EnumerateFiles(root,"*.part").Any() && MaaCache.SavedBytes(root,asset)==null);
        Require(BinaryHash(archive)==asset.Hash,"local ZIP changed");
        CheckFileCounts(updates);
        Console.WriteLine("Offline ZIP verified independently, original file kept, prior download cache removed.");
        return result;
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
        var updates=new List<MaaProgress>();
        var result=ProvisionPrivateMaa(dest,true,null,client,state=>{
            if (updates.Count==0 || updates[^1].Step!=state.Step ||
                (state.Bytes==state.Total && state.Files==state.FileCount))
                Require(MaaTransferView.Read(root)==state,"official archive progress");
            updates.Add(state);
        });
        Require(updates.Select(x=>x.Step).Distinct().SequenceEqual(new[] {MaaStep.Connecting,
            MaaStep.Downloading,MaaStep.Verifying,MaaStep.Extracting,MaaStep.Installing}));
        Require(updates.All(x=>x.Reused==asset.Size-TailProbe.Count && x.Total==asset.Size && x.Cached)
            && updates[0].Percent==99 && updates[^1].Percent==100 && !updates[^1].CanPause);
        Require(MaaProgress.Saved(dest)==null);
        CheckFileCounts(updates);
        Require(Flag(result,"ok") && probe.Requests==1,result.ToJsonString());
        Require(!Directory.EnumerateFiles(root,".maa-*").Any(),"cache remained after installation");
        Console.WriteLine($"Resumed {asset.Size-TailProbe.Count} stored bytes with one {TailProbe.Count}-byte HTTPS response.");
        return result;
    }
}
