// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;

namespace AASharp;

/// <summary>A one-use snapshot for the remaining-profile preview. No I/O.
/// The caller must still revalidate the current host and plan on submission.</summary>
public sealed class RemainingReview
{
    private JsonObject? request;
    public string Source { get; }
    public int Count { get; }

    private RemainingReview(JsonObject request,string source,int count)
    {
        this.request=request.DeepClone().AsObject();
        Source=source;
        Count=count;
    }

    static string Text(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var text) ? text : "";
    static bool? Flag(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<bool>(out var flag) ? flag : null;

    public static RemainingReview? FromPlan(JsonObject plan,string source)
    {
        if (string.IsNullOrWhiteSpace(source) || Flag(plan["ok"])!=true || Text(plan["scope"])!="profiles" ||
            plan["remaining_request"] is not JsonObject selected || Text(selected["remaining_from"])!=source ||
            Text(selected["scope"])!="profiles" || selected["profiles"] is not JsonArray {Count:>0} names ||
            selected.Any(field=>field.Key is not ("remaining_from" or "scope" or "profiles" or "overrides" or "preserve_inventory")) ||
            plan["review"] is not JsonObject summary || Text(summary["state"])!="ready" || Flag(summary["busy"])!=false ||
            summary["items"] is not JsonArray rows || rows.Count!=names.Count ||
            plan["hazards"] is not JsonArray {Count:0} || plan["missing_allow"] is not JsonArray {Count:0}) return null;
        bool? protect=selected.ContainsKey("preserve_inventory") ? Flag(selected["preserve_inventory"]) : false;
        if (!protect.HasValue || protect!=Flag(summary["preserve_inventory"])) return null;
        var unique=new HashSet<string>(StringComparer.Ordinal);
        for (int i=0;i<names.Count;i++)
        {
            string name=Text(names[i]);
            if (string.IsNullOrWhiteSpace(name) || !unique.Add(name) || rows[i] is not JsonObject row ||
                Text(row["profile"])!=name || Text(row["state"])!="ready" || row["tasks"] is not JsonArray {Count:>0} ||
                row["issues"] is not JsonArray {Count:0} || row["hazards"] is not JsonArray {Count:0} ||
                row["uses"] is not JsonArray {Count:0} || row["missing_allow"] is not JsonArray {Count:0}) return null;
        }
        return new(selected,source,names.Count);
    }

    public void Cancel() => Interlocked.Exchange(ref request,null);

    public JsonObject? Take(string current,bool confirmed)
    {
        var snapshot=Interlocked.Exchange(ref request,null);
        return confirmed && current==Source ? snapshot : null;
    }
}
