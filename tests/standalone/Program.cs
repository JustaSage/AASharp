// SPDX-License-Identifier: CC0-1.0
using System;
using System.Linq;
using System.Text.Json.Nodes;
using AASharp;

// Built with the base class library alone. No launcher or task table.
static void Check(bool ok)
{
    if (!ok) throw new InvalidOperationException("Standalone source check failed.");
}

Check(AccountNames.Validate([" １２３****４５６７ "], "Official").Single()=="123****4567");
Check(AccountNames.Selectors(["alpha***@example.org","beta***@example.org"],"txwy")
    .SequenceEqual(["alpha","beta"]));
try
{
    AccountNames.Validate(["abc","xabc"],"Bilibili");
    throw new Exception("Ambiguous login should have been rejected.");
}
catch (InvalidOperationException) { }

// Compare selectors only within a common device and client. Results are
// position pairs, so a report can identify collisions without login values.
var overlaps=QueueReview.Conflicts([
    ("server","device","abc"),
    ("server","device","ＡＢＣ＊"),
    ("server","another","abc"),
    ("other","device","abc"),
    ("server","device","")
]).ToArray();
Check(overlaps.Length==1 && overlaps[0]==(0,1));
var sample=new JsonObject {
    ["UseMedicine"]=false, ["UseStone"]=true, ["UseExpiringMedicine"]=false,
    ["PlanList"]=new JsonArray(new JsonObject {
        ["UseMedicine"]=true, ["MedicineCount"]=1, ["UseStone"]=true, ["StoneCount"]=2
    })
};
Check(QueueReview.Permissions("DepotMaintain",sample).SequenceEqual(["stone"]));
sample["UseExpiringMedicine"]=true;
Check(QueueReview.Permissions("DepotMaintain",sample).SequenceEqual(["medicine","stone"]));
sample.Remove("PlanList");
try
{
    QueueReview.Permissions("DepotMaintain",sample);
    throw new Exception("Missing plan data must not be treated as free.");
}
catch (QueueReview.DepotUnavailableException) { }
var combat=new JsonObject {
    ["StagePlan"]=new JsonArray("1-7"), ["TimesLimit"]=3, ["EnableTimesLimit"]=true,
    ["Series"]=2, ["UseMedicine"]=null, ["UseStone"]=false
};
Check(QueueReview.Combat(combat)["uneven_series"]!.GetValue<bool>());
Check(QueueReview.Permissions("Fight",combat).SequenceEqual(["medicine"]));
combat["TimesLimit"]=int.MaxValue;
Check(QueueReview.Combat(combat)["times_limit"]==null);

var evening=new DateTime(2026,12,31,23,52,0);
var day=DailyTimeline.Project([new(2,new TimeOnly(0,1),"A"),new(1,new TimeOnly(0,2),"B")],evening,"A",2);
Check(day[0].StartAt.Date==evening.Date.AddDays(1) && day[0].Mismatch && day[0].ActiveAtStart=="B");
Check(day[1].PrepareAt==evening.Date.AddDays(1) && !day[1].Mismatch);
var midnight=new DateTime(2027,1,1,0,0,0);
var overlap=DailyTimeline.Project([new(1,new TimeOnly(0,1),"B"),new(2,new TimeOnly(23,59))],midnight,"A",2);
Check(overlap[0].MissedPreparation && overlap[1].StartPreemptedBy==1);
var once=DailyTimeline.Project([new(1,new TimeOnly(0,1),"B",Repeats:false),new(2,new TimeOnly(23,59))],midnight,"A",2);
Check(once[1].StartPreemptedBy==null);

var title=WindowLabels.FormatTitle("Custom - MAA (Test) - v1.0 (已注入)");
Check(title=="MAA with AA# - Custom (Test) - v1.0" && WindowLabels.FormatTitle(title)==title);
Check(WindowLabels.FormatTray("Test (已注入)")=="Test with AA#");
Check(WindowLabels.FormatTray("Test with AA#")=="Test with AA#");

var watch=new ResourceWatch();
var start=DateTimeOffset.UnixEpoch;
var pending=new ResourceView(start,"GitHub",true,false,true);
Check(!watch.Observe(pending,start,true));
Check(!watch.Observe(pending,start.AddSeconds(4),false));
Check(watch.Observe(pending,start.AddSeconds(5),true));
watch.Finished(start.AddSeconds(6));
Check(!watch.Observe(pending with {Pending=false,Version=start.AddDays(1)},start.AddSeconds(7),true));
Check(watch.Report()?["state"]?.GetValue<string>()=="applied");
Check(typeof(AccountNames).Assembly.GetManifestResourceNames().Length==0);
Console.WriteLine("CC0 sources work without MAA, game data, Windows UI, network access or bridge binaries.");
