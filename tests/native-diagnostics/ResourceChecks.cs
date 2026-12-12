// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    static void VerifyResources(Obj gui)
    {
        static void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
        var now=DateTimeOffset.UtcNow;
        var pending=new ResourceView(now.AddDays(-3),"GitHub",true,false,true);
        var cleared=pending with { Pending=false };
        var newer=cleared with { Version=now.AddDays(-1) };
        var watch=new ResourceWatch();
        bool Tick(ResourceView view,int seconds,bool idle=true,bool retry=false) =>
            watch.Observe(view,now.AddSeconds(seconds),idle,retry);
        string Diagnostic()
        {
            var snapshot=gui.DeepClone().AsObject();
            snapshot["resource_update"]=watch.Report();
            return Str(CheckUpdates(snapshot),"resources");
        }
        Check(!Tick(pending with {Auto=false},0) && watch.State=="disabled","respect auto-download opt-out");
        Check(!Tick(pending with {Checking=true},2) && !Tick(pending with {Checking=true},25),"wait for MAA");
        Check(!Tick(cleared,26) && !Tick(newer,27) && watch.State=="applied","native download wins");
        Check(Diagnostic()=="applied","live result must supersede earlier available log");

        watch=new();
        Check(!Tick(pending,0) && !Tick(pending,4,idle:false),"leave active tasks alone");
        Check(Tick(pending,5) && watch.Running && !Tick(pending,6),"one operation per pending update");
        Check(Diagnostic()=="in_progress","task submission observes live update");
        Check(!Tick(cleared,7) && watch.State=="loading" && watch.Applying,"idle reload after merge");
        watch.Finished(now.AddSeconds(7));
        Check(!Tick(cleared,8) && watch.State=="loading","download alone is not success");
        Check(!Tick(newer,9) && watch.State=="applied" && !Tick(newer,500),"require native reload");
        Check(Str(watch.Report(),"source")=="GitHub" && Str(watch.Report(),"download_source")=="GitHub","configured source");

        watch=new();
        var mirror=pending with {Source="MirrorChyan"};
        var startup=mirror with {Pending=false};
        static bool Fallback(ResourceView view) => view.UseStartupFallback(true,true,false);
        Check(Fallback(startup) && !Fallback(cleared) && !Fallback(mirror) && !Fallback(startup with {Auto=false}) &&
            !Fallback(startup with {VerifiedSource=true}) && !Fallback(startup with {Checking=true}),"only before the first automatic update");
        Check(!startup.UseStartupFallback(false,true,false) && !startup.UseStartupFallback(true,false,false) &&
            !startup.UseStartupFallback(true,true,true),"leave startup opt-out, unverified credentials and release notes intact");
        Check(!Tick(mirror,0) && Tick(mirror,4) && Str(watch.Report(),"source")=="MirrorChyan" &&
            Str(watch.Report(),"download_source")=="GitHub","no CDK uses the built-in public download without changing settings");
        watch.Finished(now.AddSeconds(5));
        Check(!Tick(mirror,6) && watch.State=="retry","failed public download");
        var verified=mirror with {VerifiedSource=true};
        Check(!Tick(verified,7) && !Tick(verified with {Checking=true},20) && watch.Applying &&
            Diagnostic()=="in_progress","newly verified native source takes priority");
        Check(!Tick(verified,21) && Tick(verified,25) && watch.DownloadSource=="MirrorChyan","retry using the selected source");
        watch.Finished(now.AddSeconds(27));
        Check(!Tick(verified with {Pending=false,Version=newer.Version},28) &&
            Str(watch.Report(),"download_source")=="MirrorChyan" && !watch.Applying,"verified channel preserved");

        watch=new();
        Check(!Tick(pending,0) && Tick(pending,4),"pending at startup");
        watch.Finished(now.AddSeconds(10));
        Check(!Tick(pending,11) && watch.State=="retry" && !Tick(pending,70),"back off network errors");
        Check(Tick(pending,71) && !Tick(pending,72,retry:true),"ignore retry while running");
        watch.Finished(now.AddSeconds(73));
        Check(!Tick(pending,74) && watch.RetryAt==now.AddSeconds(194),"second retry delay");
        Check(Tick(pending,75,retry:true),"explicit retry");
        watch.Finished(now.AddSeconds(76));
        Check(!Tick(cleared,77) && !Tick(cleared,199) && watch.State=="unverified","no false success on silent reload failure");
        Check(!Tick(newer,200) && watch.State=="applied","late reload");
        watch=new();
        Check(!Tick(pending,0) && !Tick(pending with {Auto=false},8),"honor opt-out during grace period");
        Check(!Tick(pending with {Checking=true},10) && !Tick(cleared,11),"completed by native updater");
        Check(!Tick(pending with {Version=DateTimeOffset.MinValue},12) &&
            !Tick(pending with {Version=DateTimeOffset.MinValue},60),"unknown baseline");
        Console.WriteLine("MAA resource auto-update, idle gating, retries, reload and live diagnostics OK");
    }
}
