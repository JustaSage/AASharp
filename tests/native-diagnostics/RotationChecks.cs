// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    static void TestRotationHistory()
    {
        static void Check(bool condition,string detail)
        {
            if (!condition) throw new InvalidOperationException(detail);
        }

        // Simulate only confirmed wake-up steps. No launcher, device or clock
        // change. Cross midnight and keep a separate batch with the same name.
        var origin=new DateTimeOffset(2022,12,31,23,40,0,TimeSpan.Zero);
        static string Key(int value)=>value.ToString("x32");
        Obj Run(int id,int count,string[] names,int minute,Obj? previous=null,bool continuation=true)
        {
            var when=origin.AddMinutes(minute);
            var started=when.ToUnixTimeMilliseconds()/1000d;
            var job=new Obj { ["id"]=Key(id),["state"]="queued",["scope"]="profiles",["worker_protocol"]=1,
                ["total"]=names.Length,["created"]=started,["completed"]=new Arr(),["receipts"]=new Arr(),
                ["request"]=new Obj { ["scope"]="profiles",["profiles"]=AccountStrings(names),["private"]="never copy" },
                ["profile_phases"]=JsonSerializer.SerializeToNode(new bool[names.Length]) };
            if (previous!=null)
            {
                CarryReceipts(previous,job,when);
                if (continuation)
                {
                    job["continued_from"]=Str(previous,"id");
                    CarryRotation(previous,job,when);
                }
            }
            for (int i=1;i<=count;i++)
            {
                string token=Key(1000*id+i);
                job["completed"]!.AsArray().Add(i);
                job["receipts"]!.AsArray().Add(new Obj {["id"]=token,["mode"]="switch",["index"]=i,
                    ["account_verification"]="selected_row",["confirmed_time"]=started+i,
                    ["evidence"]=new Arr("StartUp:Completed") });
                job["receipt"]=token;
                job["submission_pending"]=false;
            }
            job["updated"]=started+count+1;
            job["index"]=count;
            job["state"]=count==names.Length ? "completed" : "stopped";
            return JsonNode.Parse(Json(job))!.AsObject();
        }

        var other=Run(1,1,["Alpha"],0);
        var first=Run(2,2,["Alpha","Beta","Gamma","Delta","Omega"],10,other,false);
        var second=Run(3,1,["Gamma","Delta","Omega"],30,first);
        var third=Run(4,2,["Delta","Omega"],60,second);
        var initial=DescribeProgress(first)!;
        Check(initial["rotation"]==null && Flag(initial,"can_preview_remaining"),"an unrelated run is not a continuation");
        var midway=DescribeProgress(second)!;
        Check(Int(midway["rotation"],"total")==5 && Int(midway["rotation"],"confirmed")==3 &&
            Int(midway,"total")==3 && Int(midway,"confirmed")==1 && Flag(midway,"can_preview_remaining") &&
            Int(midway["items"]![2],"rotation_index")==5,"first continuation retains local numbering and boundary");
        var summary=DescribeProgress(third)!;
        Check(summary["profile_return"]==null,"a legacy run without the starting identity cannot confirm restoration");
        var returned=third.DeepClone().AsObject();
        returned["worker_pid"]=319;
        returned["target"]=new Arr("windows",319,"private profile","Official","adb","private device");
        returned["hosted_origin"]=new Arr("windows",315,"private profile","Official","adb","private device");
        var final=DescribeProgress(returned)!;
        Check(Str(final["profile_return"],"state")=="confirmed" && Str(final,"next_action")=="done" &&
            !Json(final).Contains("private") && ProgressText(final,false).Contains("starting profile at completion"),
            "successful final profile is verified against this submission's starting identity without exposing it");
        foreach (var edit in new Action<Obj>[] {
            data=>data["state"]="stopped", data=>data["state"]="needs_attention", data=>data["state"]="failed",
            data=>data["target"]![2]="other profile", data=>data["target"]![3]="Bilibili",
            data=>data["target"]![5]="another device", data=>data["target"]![1]=314,
            data=>data["hosted_origin"]=new Arr(), data=>data["hosted_origin"]![1]=null
        })
        {
            var changed=returned.DeepClone().AsObject();
            edit(changed);
            var ended=DescribeProgress(changed)!;
            Check(CheckStartingProfile(ended) && Str(ended,"next_action")=="check_run" &&
                Int(ended["rotation"],"confirmed")==5 && Str(ended,"state")=="queues_completed" &&
                !Flag(ended,"can_preview_remaining") && ProgressText(ended,true).Contains("无需重跑") &&
                !Json(ended).Contains("private"),"unconfirmed restoration does not erase successful queues or offer a replay");
        }
        var full=summary["rotation"]!;
        Check(Int(full,"total")==5 && Int(full,"confirmed")==5 && Int(full,"runs")==3 &&
            Int(full,"earlier_confirmed")==3 && Int(summary,"total")==2 && Int(summary,"confirmed")==2 &&
            Int(summary["items"]![0],"index")==1 && Int(summary["items"]![0],"rotation_index")==4 &&
            !Flag(summary,"can_preview_remaining"),"five profiles, three runs, unrelated records excluded");
        Check(ProgressText(summary,true).Contains("5 / 5") && ProgressText(summary,false).Contains("5 of 5") &&
            !Json(full).Contains(Key(2)) && !Json(full).Contains(DiagnosticHash("Alpha")) &&
            !Json(third["rotation_trace"]!).Contains("Alpha") && !Json(third["rotation_trace"]!).Contains("never copy"),
            "no names, extra request data or historical identifiers in the sequence metadata");
        int reads=0;
        string[] Labels() { reads++; return ["Gamma","Another","Alpha","Beta2","control\nname"]; }
        var compact=DescribeProgress(third,Labels,includeEarlier:false)!;
        Check(compact["rotation"]!["earlier"]==null && reads==0 &&
            Int(compact["rotation"],"confirmed")==5,"brief does not resolve historical labels");
        var expanded=DescribeProgress(third,Labels)!;
        var old=expanded["rotation"]!["earlier"]!.AsArray();
        Check(reads==1 && old.Count==3 && Str(old[0],"profile")=="Alpha" && old[1]!["profile"]==null &&
            Str(old[2],"profile")=="Gamma" && Int(old[2],"run")==2 && Int(old[2],"index")==1 &&
            Int(old[2],"rotation_index")==3 && !Json(old).Contains("Another") &&
            old.All(row=>Str(row,"state")=="completed" && row!["completed_tasks"]![0]!.GetValue<string>()=="StartUp") &&
            Str(old[0],"confirmed_at")==Str(initial["items"]![0],"confirmed_at") &&
            Str(old[2],"confirmed_at")==Str(midway["items"]![0],"confirmed_at"),"earlier receipts are ordered, not joined by name");
        Check(Json(DescribeProgress(third,()=>throw new TimeoutException())!)==Json(summary) &&
            !Json(full).Contains("Alpha") && ProgressText(summary,true).Contains("第 1 份配置 · 接续前已完成") &&
            ProgressText(expanded,false).Contains("3. Gamma · completed earlier") &&
            ProgressText(expanded,true).Contains("4. Delta · 已完成"),"missing names preserve original positions and times");

        static Obj Review(params string[] labels) => new Obj { ["items"]=new Arr(labels.Select(name=>
            (JsonNode)new Obj { ["profile"]=name,["tasks"]=new Arr("StartUp"),["combat"]=new Arr() }).ToArray()) };
        var remaining=Review("Delta","Omega");
        string beforePreview=Json(second);
        AttachRotationReview(second,remaining,Labels());
        var excluded=remaining["rotation"]!["completed_items"]!.AsArray();
        Check(excluded.Count==3 && Str(excluded[0],"profile")=="Alpha" && excluded[1]!["profile"]==null &&
            Int(excluded[1],"rotation_index")==2 && Str(excluded[2],"profile")=="Gamma" &&
            Int(excluded[2],"run")==2 && Int(excluded[2],"index")==1 && Int(excluded[2],"rotation_index")==3 &&
            Int(remaining["items"]![0],"rotation_index")==4 && Int(remaining["items"]![1],"rotation_index")==5 &&
            beforePreview==Json(second) && !Json(remaining).Contains(Key(3)) && !Json(remaining).Contains("Another"),
            "two interrupted segments are separate from the remaining request");
        var mismatched=Review("Omega","Delta");
        AttachRotationReview(second,mismatched,Labels());
        Check(mismatched["rotation"]==null && mismatched["items"]![0]!["rotation_index"]==null,
            "no original ordinals on a reordered preview");
        var unknown=second.DeepClone().AsObject();
        unknown.Remove("rotation_trace");
        var tail=Review("Delta","Omega");
        AttachRotationReview(unknown,tail,Labels());
        Check(Str(tail["rotation"],"state")=="unavailable" && tail["rotation"]!["total"]==null &&
            Int(tail["rotation"],"last_run_confirmed")==1 && tail["items"]![0]!["rotation_index"]==null,
            "no invented totals after missing historical data");

        var longList=Enumerable.Range(1,23).Select(i=>"Queue "+i).ToArray();
        var start=Run(10,10,longList,100);
        var end=Run(11,12,longList[10..],110,start);
        end["state"]="failed";
        end["index"]=13;
        end["submission_pending"]=true;
        var endReport=DescribeProgress(end,()=>longList)!;
        string display=ProgressText(endReport,true);
        Check(display.Contains("接续前另有 4 份已完成") && display.Contains("另有 7 份") &&
            display.Contains("23. Queue 23 · 结果待核对") && Int(endReport["rotation"],"confirmed")==22,
            "long output keeps a late item needing review visible");

        var checking=third.DeepClone().AsObject();
        checking["completed"]=new Arr(1);
        checking["state"]="failed";
        var check=DescribeProgress(checking)!;
        Check(check["profile_return"]==null && Int(check["rotation"],"confirmed")==4 && Str(check["items"]![1],"state")=="check" &&
            !Flag(check,"can_preview_remaining"),"an unfinished current profile cannot count as completed");
        var running=Run(5,0,["Delta","Omega"],62,second);
        running["state"]="preparing";
        running["index"]=1;
        var live=DescribeProgress(running)!;
        Check(Int(live["rotation"],"confirmed")==3 && Str(live["items"]![0],"state")=="active" &&
            Int(live["items"]![0],"rotation_index")==4,"the active item retains its original position");
        var writing=running.DeepClone().AsObject();
        var savedAt=origin.AddMinutes(62).AddSeconds(1);
        var deadline=savedAt.AddSeconds(ProfileHandoffSeconds);
        writing["worker_pid"]=317;
        writing["submission_pending"]=false;
        writing["worker_birth"]=savedAt.UtcTicks;
        writing["target"]=new Arr("windows",317,"Gamma","Official","adb","private device");
        writing["hosted_origin"]=new Arr("windows",318,"private origin","Official","adb","private device");
        writing["next_profile"]="Delta";
        writing["hosted_handoff"]=new Obj { ["mac"]=new string('a',64),["folder"]="private path",
            ["version"]=BuildVersion,["expires"]=deadline.ToUnixTimeMilliseconds()/1000d };
        Obj Transfer(Obj data,DateTimeOffset moment) =>
            SavedHandoff(data,ReadProgress(data)!.Value,live["items"]!.AsArray(),moment)!;
        string savedBytes=Json(writing);
        var waiting=Transfer(writing,savedAt);
        Check(Str(waiting,"state")=="waiting" && Str(waiting,"phase")=="switch_profile" &&
            Int(waiting,"index")==1 && Int(waiting,"rotation_index")==4 &&
            Str(Transfer(writing,deadline.AddMilliseconds(-1)),"state")=="waiting" &&
            Str(Transfer(writing,deadline),"state")=="expired" &&
            HandoffText(waiting,true).Contains("第 4 份配置") &&
            !Json(waiting).Contains("private") && !Json(waiting).Contains("mac") &&
            Json(writing)==savedBytes,"read-only transfer window at the exact deadline");
        foreach (var edit in new Action<Obj>[] {
            data=>data["next_profile"]="unexpected",
            data=>data["worker_pid"]=0,
            data=>data["worker_birth"]=null,
            data=>data["target"]![2]="Delta",
            data=>data["hosted_handoff"]!["expires"]=long.MaxValue,
            data=>data["hosted_handoff"]!["version"]="different",
            data=>data["hosted_handoff"]!["mac"]="?",
            data=>data["submission_pending"]=true,
            data=>data["receipt"]=Key(777),
            data=>data.Remove("hosted_origin")
        })
        {
            var changed=writing.DeepClone().AsObject();
            edit(changed);
            var rejected=Transfer(changed,savedAt);
            Check(Str(rejected,"state")=="unverified" && rejected["index"]==null &&
                rejected["phase"]==null && Str(rejected,"next_action")=="check_run",
                "never infer a clean switch from a contradictory or incomplete checkpoint");
        }
        var conflict=new Obj { ["id"]=Str(writing,"id"),["state"]="preparing",
            ["worker_pid"]=317,["progress"]=new Obj { ["handoff"]=waiting } };
        var switching=new Obj { ["pid"]=317,["profile_restart_pending"]=true,["idle"]=false };
        Check(Str(ActivityReport(conflict,switching),"state")=="workflow" && Str(waiting,"state")=="waiting",
            "a restart acknowledged by the matching host keeps the queue busy");
        switching["pid"]=318;
        var otherHost=conflict.DeepClone().AsObject();
        Check(Str(ActivityReport(otherHost,switching),"next_action")=="check_run",
            "a different GUI cannot confirm a saved restart");
        switching["pid"]=317;
        switching["run"]=new Obj { ["state"]="running" };
        Check(Str(ActivityReport(conflict.DeepClone().AsObject(),switching),"next_action")=="check_run",
            "a running queue overrides the expected gap");
        Check(Str(ActivityReport(conflict,new Obj { ["idle"]=false }),"next_action")=="check_run" &&
            Str(waiting,"state")=="unverified","unrelated busy GUI must not imply a clean handoff");

        void Unavailable(Obj data)
        {
            string before=Json(data);
            var view=DescribeProgress(data,()=>throw new Exception("invalid history must not resolve labels"))!;
            Check(Str(view["rotation"],"state")=="unavailable" && view["rotation"]!["total"]==null &&
                view["items"]![0]!["rotation_index"]==null && Int(view,"confirmed")==2 && before==Json(data),
                "invalid or missing history never changes the local receipt or invents a total");
        }
        foreach (var edit in new Action<Obj>[] {
            data=>data.Remove("rotation_trace"),
            data=>data.Remove("prior_receipts"),
            data=>data["continued_from"]=Key(1),
            data=>data["id"]=Key(9),
            data=>data["rotation_trace"]!["checksum"]="broken",
            data=>data["rotation_trace"]!["parts"]![0]!["Completed"]=1,
            data=>data["rotation_trace"]!["parts"]![1]!["Batch"]=Key(2),
            data=>data["rotation_trace"]!["parts"]![0]="invalid",
            data=>data["request"]!["profiles"]=new Arr("Omega","Delta"),
            data=>data["prior_receipts"]!["checksum"]="missing"
        })
        {
            var changed=third.DeepClone().AsObject();
            edit(changed);
            Unavailable(changed);
        }
        var missing=second.DeepClone().AsObject();
        missing.Remove("rotation_trace");
        Unavailable(Run(6,2,["Delta","Omega"],70,missing));
        Unavailable(Run(7,2,["Omega","Delta"],80,second));
        Unavailable(Run(8,2,["Delta","Omega"],60*50,second));
        var independent=Run(9,2,["Delta","Omega"],70,second,false);
        Check(DescribeProgress(independent)!["rotation"]==null,"never link an ordinary submission by name");
        Console.WriteLine("Rotation totals: two continuations, five profiles, midnight, missing history, reordering and partial evidence OK");
    }
}
