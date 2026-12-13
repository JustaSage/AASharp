// SPDX-License-Identifier: CC0-1.0
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AASharp;

/// <summary>Check JSON input against a trusted, bounded tool definition.
/// Only returns schema fields, expected constraints and array positions.
/// Does not inspect the environment, invoke tools or authorize operations.</summary>
public static class ToolArguments
{
    public sealed record Issue(string Path,string Rule,JsonNode Expected);

    /// <summary>Supports objects, arrays of strings, strings, booleans and
    /// signed 64-bit integers. This is a small schema subset, not a general
    /// JSON Schema engine. Pass a matcher for any declared string patterns.
    /// The matcher receives the trusted pattern followed by the input.</summary>
    public static Issue? Check(JsonObject schema,JsonNode? value,Func<string,string,bool>? match=null)
    {
        Issue? Visit(JsonObject shape,JsonNode? given,string path)
        {
            string type=shape["type"]!.GetValue<string>();
            Issue TypeError()=>new(path,"type",JsonValue.Create(type)!);
            Issue Constraint(string key)=>new(path,key,shape[key]!.DeepClone());
            switch (type)
            {
                case "object":
                {
                    if (given is not JsonObject obj) return TypeError();
                    if (shape["required"] is JsonArray required)
                        foreach (var name in required)
                        {
                            string key=name!.GetValue<string>();
                            if (!obj.ContainsKey(key)) return new(path+"."+key,"required",name.DeepClone());
                        }
                    if (obj.Count<Number(shape,"minProperties",0)) return Constraint("minProperties");
                    var props=shape["properties"] as JsonObject;
                    foreach (var (key,field) in obj)
                    {
                        if (props?[key] is not JsonObject rule)
                        {
                            if (shape["additionalProperties"]?.GetValue<bool>()!=false) continue;
                            var allowed=new JsonArray();
                            if (props!=null) foreach (var pair in props) allowed.Add(pair.Key);
                            return new(path,"additionalProperties",allowed);
                        }
                        if (Visit(rule,field,path+"."+key) is {} problem) return problem;
                    }
                    return null;
                }
                case "array":
                {
                    if (given is not JsonArray list) return TypeError();
                    if (list.Count<Number(shape,"minItems",0)) return Constraint("minItems");
                    if (list.Count>Number(shape,"maxItems",int.MaxValue)) return Constraint("maxItems");
                    var rule=shape["items"]!.AsObject();
                    if (rule["type"]!.GetValue<string>()!="string") throw new NotSupportedException("Expected string items");
                    HashSet<string>? seen=shape["uniqueItems"]?.GetValue<bool>()==true ? new(StringComparer.Ordinal) : null;
                    for (int i=0;i<list.Count;i++)
                    {
                        string at=path+"["+i.ToString(CultureInfo.InvariantCulture)+"]";
                        if (Visit(rule,list[i],at) is {} problem) return problem;
                        if (seen!=null && !seen.Add(list[i]!.GetValue<string>()))
                            return new(at,"uniqueItems",JsonValue.Create(true)!);
                    }
                    return null;
                }
                case "string":
                    if (given is not JsonValue text || !text.TryGetValue<string>(out var value)) return TypeError();
                    if (shape["enum"] is JsonArray options && !options.Any(option=>option!.GetValue<string>()==value))
                        return Constraint("enum");
                    if (shape["pattern"] is JsonValue pattern)
                    {
                        if (match==null) throw new NotSupportedException("No matcher for this pattern");
                        if (!match(pattern.GetValue<string>(),value)) return Constraint("pattern");
                    }
                    return null;
                case "boolean":
                    return given?.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? null : TypeError();
                case "integer":
                    if (given?.GetValueKind()!=JsonValueKind.Number || !Integer(given,out long n)) return TypeError();
                    if (n<Number(shape,"minimum",long.MinValue)) return Constraint("minimum");
                    if (n>Number(shape,"maximum",long.MaxValue)) return Constraint("maximum");
                    return null;
                default: throw new NotSupportedException("Unsupported tool field type");
            }
        }
        return Visit(schema,value,"$");
    }

    static bool Integer(JsonNode value,out long number) => long.TryParse(value.ToJsonString(),
        NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out number);
    static long Number(JsonObject shape,string key,long fallback) => shape[key] is not {} value ? fallback :
        Integer(value,out long number) ? number : throw new NotSupportedException("Expected an integer bound");
}
