// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace AASharp;

/// <summary>Read-only analysis of task snapshots. No GUI, account files, network or clock.</summary>
public static class QueueReview
{
    // Return positions only. A caller can report both affected profiles without
    // ever putting identifiers in a result, a persistent receipt or an exception.
    public static IEnumerable<(int Left, int Right)> Conflicts(
        IReadOnlyList<(string Client, string Device, string Selector)> inputs)
    {
        var keys=inputs.Select(t=>t.Selector.Normalize(NormalizationForm.FormKC)
            .Replace("ß","ss").Replace("ẞ","ss").ToUpperInvariant()).ToArray();
        for (int i=0;i<keys.Length;i++)
        {
            if (keys[i].Length==0) continue;
            for (int j=0;j<i;j++)
            {
                if (keys[j].Length==0 || inputs[i].Client!=inputs[j].Client ||
                    inputs[i].Device!=inputs[j].Device) continue;
                if (keys[i].Contains(keys[j],StringComparison.Ordinal) ||
                    keys[j].Contains(keys[i],StringComparison.Ordinal)) yield return (j,i);
            }
        }
    }

    static bool True(JsonObject fields, string name) =>
        fields[name] is JsonValue value && value.TryGetValue<bool>(out bool enabled) && enabled;

    // A null three-state option in MAA can mean enabled for this run.
    static bool Checked(JsonObject fields, string name) =>
        fields.ContainsKey(name) && (fields[name] is not JsonValue v || !v.TryGetValue<bool>(out bool on) || on);

    static int? Number(JsonObject fields, string name) =>
        fields[name] is JsonValue value && value.TryGetValue<int>(out int n) && n>=0 ? n : null;

    static bool DepotToggle(JsonObject row, string key)
    {
        if (row[key] is JsonValue value && value.TryGetValue<bool>(out bool b)) return b;
        throw new DepotUnavailableException();
    }

    public sealed class DepotUnavailableException() :
        InvalidOperationException("无法核对库存保持的补给设置，请更新 AA# 或在本轮排除库存保持");

    // MAA applies a task-wide gate and a per-plan gate to ordinary refills.
    // Expiring medicine has a separate task-level switch and no bottle limit.
    static (bool Medicine,bool Stone) Depot(JsonObject settings)
    {
        if (settings["PlanList"] is not JsonArray plans) throw new DepotUnavailableException();
        bool allowMedicine=DepotToggle(settings,"UseMedicine");
        bool allowStone=DepotToggle(settings,"UseStone");
        bool medicine=DepotToggle(settings,"UseExpiringMedicine") && plans.Count>0;
        bool stone=false;
        foreach (var item in plans)
        {
            if (item is not JsonObject plan) throw new DepotUnavailableException();
            if (allowMedicine && DepotToggle(plan,"UseMedicine"))
                medicine|=(Number(plan,"MedicineCount") ?? throw new DepotUnavailableException())>0;
            if (allowStone && DepotToggle(plan,"UseStone"))
                stone|=(Number(plan,"StoneCount") ?? throw new DepotUnavailableException())>0;
        }
        return (medicine,stone);
    }

    /// <summary>All permissions needed by one effective task before applying user approvals.</summary>
    public static string[] Permissions(string kind, JsonObject settings)
    {
        if (kind=="Award") return True(settings,"FreeGacha") ? ["free_gacha"] : [];
        if (kind is not ("Fight" or "DepotMaintain")) return [];
        var (medicine,stone) = kind=="DepotMaintain" ? Depot(settings) :
            (Checked(settings,"UseMedicine") || True(settings,"UseExpiringMedicine") ||
                True(settings,"UseExpireMedicineForActivity"), Checked(settings,"UseStone"));
        return (medicine,stone) switch {
            (true,true)=>["medicine","stone"],(true,false)=>["medicine"],(false,true)=>["stone"],_=>[]
        };
    }

    /// <summary>Summarize the effective combat settings. A limit is not a predicted clear count.</summary>
    public static JsonObject Combat(JsonObject settings)
    {
        var details=new JsonObject();
        var stages=new JsonArray();
        if (settings["StagePlan"] is JsonArray list)
            foreach (var item in list)
                if (item is JsonValue value && value.TryGetValue<string>(out string? stage) &&
                    !string.IsNullOrWhiteSpace(stage)) stages.Add(stage);
        details["stages"]=stages;
        int? limit=Checked(settings,"EnableTimesLimit") ? Number(settings,"TimesLimit") : null;
        if (limit==int.MaxValue) limit=null;
        int? series=Number(settings,"Series");
        details["times_limit"]=limit;
        details["series"]=series;
        if (series>1 && limit>0 && limit%series!=0) details["uneven_series"]=true;
        if (True(settings,"UseWeeklySchedule")) details["weekly"]=true;
        if (True(settings,"UseOptionalStage")) details["optional_stage"]=true;
        if (True(settings,"UseCustomAnnihilation")) details["custom_annihilation"]=true;
        if (Checked(settings,"EnableTargetDrop")) details["drop_target"]=true;
        if (Checked(settings,"UseStone")) details["stone_limit"]=Number(settings,"StoneCount");
        if (Checked(settings,"UseMedicine")) details["medicine_limit"]=Number(settings,"MedicineCount");
        if (True(settings,"UseExpiringMedicine")) details["expiring_medicine"]=true;
        if (True(settings,"UseExpireMedicineForActivity")) details["activity_medicine"]=true;
        return details;
    }

    /// <summary>Possible additional effects. These are not permission grants.</summary>
    public static string[] Effects(string kind,JsonObject settings)
    {
        var effects=new List<string>();
        switch(kind)
        {
            case "Infrast": effects.Add("base_orders"); break;
            case "Recruit":
                if (Checked(settings,"UseExpedited")) effects.Add("expedited");
                if (Enumerable.Range(3,4).Any(n=>True(settings,$"Level{n}Choose"))) effects.Add("recruitment");
                break;
            case "Mall":
                if (True(settings,"Shopping")) effects.Add("credits");
                if (True(settings,"CreditFight")) effects.Add("credit_fight");
                break;
            case "DepotMaintain": effects.Add("depot_combat"); break;
        }
        return effects.ToArray();
    }
}
