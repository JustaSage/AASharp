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
        var full=summary["rotation"]!;
        Check(Int(full,"total")==5 && Int(full,"confirmed")==5 && Int(full,"runs")==3 &&
            Int(full,"earlier_confirmed")==3 && Int(summary,"total")==2 && Int(summary,"confirmed")==2 &&
            Int(summary["items"]![0],"index")==1 && Int(summary["items"]![0],"rotation_index")==4 &&
            !Flag(summary,"can_preview_remaining"),"five profiles, three runs, unrelated records excluded");
        Check(ProgressText(summary,true).Contains("5 / 5") && ProgressText(summary,false).Contains("5 of 5") &&
            !Json(full).Contains(Key(2)) && !Json(full).Contains(DiagnosticHash("Alpha")) &&
            !Json(third["rotation_trace"]!).Contains("Alpha") && !Json(third["rotation_trace"]!).Contains("never copy"),
            "no names, extra request data or historical identifiers in the sequence metadata");

        var checking=third.DeepClone().AsObject();
        checking["completed"]=new Arr(1);
        checking["state"]="failed";
        var check=DescribeProgress(checking)!;
        Check(Int(check["rotation"],"confirmed")==4 && Str(check["items"]![1],"state")=="check" &&
            !Flag(check,"can_preview_remaining"),"an unfinished current profile cannot count as completed");
        var running=Run(5,0,["Delta","Omega"],62,second);
        running["state"]="preparing";
        running["index"]=1;
        var live=DescribeProgress(running)!;
        Check(Int(live["rotation"],"confirmed")==3 && Str(live["items"]![0],"state")=="active" &&
            Int(live["items"]![0],"rotation_index")==4,"the active item retains its original position");

        void Unavailable(Obj data)
        {
            string before=Json(data);
            var view=DescribeProgress(data)!;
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
