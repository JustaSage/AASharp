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
        var running=new Version(6,23,3,0);
        string folder=Str(gui,"maa_dir");
        string name=$"MAAComponent-OTA-v6.23.3_v6.23.4-win-{WindowsArch}.zip";
        string path=Path.Combine(folder,name);
        Obj Read(string file,string target="v6.23.4")=>ProgramStatus(running,target,file,folder)!;
        Check(Str(Read(""),"state")=="no_package" && Str(Read(name),"state")=="unverified",
            "a version alone does not imply a queued update");
        using (File.Create(path)) { }
        Check(Str(Read(name),"state")=="unverified","empty download");
        File.WriteAllText(path,"test presence only");
        var local=Read(name);
        Check(JsonNode.DeepEquals(local,Read(path)) && Flag(local,"known_version") &&
            Str(local,"running_version")=="v6.23.3" && Str(local,"target_version")=="v6.23.4" &&
            Str(local,"state")=="restart_pending" && !Json(local).Contains(".zip"),"local update at restart");
        var summary=UpdateSummary(new Obj { ["program_update"]=local.DeepClone() });
        Check(summary.Contains("v6.23.3") && summary.Contains("v6.23.4") && summary.Contains("next launch"),
            "distinct running and pending versions");
        foreach (string invalid in new[] { "../"+name,@"\\example\private\"+name, name+".temp",name+":private",
            name.Replace("6.23.3","6.23.2"), name.Replace(WindowsArch,"other"), "https://private/"+name })
        {
            var problem=Read(invalid);
            Check(Str(problem,"state")=="unverified" && !Json(problem).Contains("private"),"no unknown package paths");
        }
        File.Delete(path);
        Check(Str(Read(name),"state")=="unverified","stale package state");
        string full=$"MAA-v6.23.5-win-{WindowsArch}.zip";
        File.WriteAllText(Path.Combine(folder,full),"future");
        var future=Read(full,"v6.23.5");
        Check(Str(future,"state")=="restart_pending" && !Flag(future,"known_version") &&
            ProgramNotice(future,false).Contains("hasn't verified"),"no compatibility promise for a later version");
        File.Delete(Path.Combine(folder,full));
        var host=new Obj { ["profile"]="a",["program_update"]=future };
        future["extra"]="private";
        future["known_version"]=true;
        Check(RotationUpdate(host,["a"])==null && RotationUpdate(host,["b"]) is {} note &&
            !Json(note).Contains("private") && !Flag(note,"known_version"),"only a switch carries the normalized status");
        future["target_version"]="v6.23.4 private";
        Check(Str(ProgramReport(host),"state")=="unverified" && !Json(ProgramReport(host)!).Contains("private"),
            "untrusted target");
        Console.WriteLine("Pending restart: current and target versions, missing packages, unexpected names and future releases verified.");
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
        foreach (var initial in new[] { cleared, pending, cleared with {Auto=false}, cleared with {Checking=true} })
        foreach (bool enabled in new[] {true,false})
        foreach (bool first in new[] {true,false})
        {
            watch=new();
            watch.OnStartup(initial,enabled,first);
            Check(watch.WaitingForUpgradeCheck==(initial==cleared && enabled && first),"only after a program upgrade");
        }
        foreach (var changed in new[] { pending, newer, cleared with {Auto=false}, cleared with {Checking=true}, cleared })
        {
            watch=new();
            watch.OnStartup(cleared,true,true);
            Check(!watch.TryBeginUpgradeCheck(changed,changed!=cleared,true,true) && !watch.WaitingForUpgradeCheck &&
                !watch.TryBeginUpgradeCheck(cleared,true,true,true),"cancel when disabled or already checked");
        }
        watch=new();
        var unknown=cleared with {Version=DateTimeOffset.MinValue};
        watch.OnStartup(unknown,true,true);
        Check(!watch.TryBeginUpgradeCheck(unknown,true,true,true) &&
            !watch.TryBeginUpgradeCheck(cleared,true,false,true) &&
            !watch.TryBeginUpgradeCheck(cleared,true,true,false) && watch.WaitingForUpgradeCheck,
            "wait for version, first-boot handler and idle host");
        Check(watch.TryBeginUpgradeCheck(cleared,true,true,true) && !Tick(cleared,1) &&
            watch.State=="checking" && watch.Applying && Diagnostic()=="in_progress" &&
            UpdateSummary(new Obj { ["resource_update"]=watch.Report() }).Contains("Checking game resources"),
            "protect the post-update check and explain it in the CLI");
        Check(!Tick(pending,3) && !Tick(pending,9,retry:true) &&
            !watch.TryBeginUpgradeCheck(cleared,true,true,true),"no parallel update during the check");
        watch.EndUpgradeCheck();
        Check(!Tick(pending,10) && !Tick(pending,12) && Tick(pending,13),"normal grace period after check");
        watch.Finished(now.AddSeconds(15));
        Check(!Tick(newer,16) && watch.State=="applied" && !watch.Applying &&
            !watch.TryBeginUpgradeCheck(newer,true,true,true),"reloaded after upgrade, exactly once");
        watch=new();
        watch.OnStartup(cleared,true,true);
        Check(watch.TryBeginUpgradeCheck(cleared,true,true,true) && !Tick(cleared,0),"second launch");
        watch.EndUpgradeCheck();
        Check(!Tick(cleared,1) && watch.State=="watching" && !watch.Applying &&
            !watch.TryBeginUpgradeCheck(cleared,true,true,true),"no false success or repeated check");
        Console.WriteLine("MAA resource auto-update, idle gating, retries, reload and live diagnostics OK");
    }
}
