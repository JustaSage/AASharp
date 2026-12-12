// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
// Offline doubles. These tests cannot launch an emulator, write to a real bridge or start a game task.
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Diagnostics;
global using System.Globalization;
global using System.Text.RegularExpressions;
global using Obj = System.Text.Json.Nodes.JsonObject;
global using Arr = System.Text.Json.Nodes.JsonArray;
namespace AASharp;

internal static partial class Cli
{
    static readonly Obj Gui = new() { ["platform"]="windows", ["client"]="Official", ["connection"]="adb", ["pid"]=321,
        ["address"]="fixture", ["adb"]="fake", ["idle"]=true, ["profile"]="Default" };
    static readonly Dictionary<string,Obj> Configs = [];
    static readonly List<string> Calls = [];
    static string Dir => throw new Exception("No screenshot may be saved by a mock");
    static string ResourceText(string name)
    {
        using var stream = typeof(Cli).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
    static string Str(JsonNode? node,string key,string fallback="") => node?[key]?.GetValue<string>() ?? fallback;
    static int Int(JsonNode? node,string key,int fallback=0) => node?[key]?.GetValue<int>() ?? fallback;
    static bool Flag(JsonNode? node,string key,bool fallback=false) => node?[key]?.GetValue<bool>() ?? fallback;
    static double Num(JsonNode? node,string key,double fallback=0) => node?[key] is JsonNode n ?
        double.Parse(n.ToJsonString(),CultureInfo.InvariantCulture) : fallback;
    static bool Same(Obj a,Obj b) => JsonNode.DeepEquals(a,b);
    static void Require(bool condition,string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    static bool Active() => false;
    static Obj Connected(bool launch=false, bool skipAutoRun=true) => Gui;
    static IDisposable Lock() => new MemoryStream();
    static Obj ResolveDevice(Obj gui,Action? cancel=null) => gui;
    static (string adb,string addr) Emulator(Obj gui,Action? cancel=null) => ("fake","fixture");
    static Dictionary<string,Obj> ProfileInventory(Obj gui) => Configs;
    static string Wake(Obj snapshot) => Str(snapshot, "name");
    static Obj Rpc(string action, Obj? args=null, double timeout=8)
    {
        Calls.Add(action);
        if (action=="status") return Gui;
        if (action=="sync" && args?["accounts"] is Arr names && Int(args,"pid")==321 &&
            Str(args,"expected_profile")=="Default" && Str(args,"address")=="fixture" && Str(args,"client")=="Official")
        {
            foreach (var n in names)
            {
                var profile = Gui.DeepClone().AsObject();
                profile["name"]=n!.DeepClone();
                Configs.Add("copy-" + Configs.Count, profile);
            }
            return new Obj { ["count"]=names.Count };
        }
        throw new Exception("Unexpected RPC " + action);
    }
    static byte[] CaptureFrame(Obj gui) => throw new Exception("Unexpected capture");
    static string DisplayDump = "";
    static readonly Dictionary<string,string> AdbFixtures = [];
    static readonly List<string> AdbQueries = [];
    static string AdbRun(string adb, params string[] args)
    {
        if (adb!="fake" || !args.Take(2).SequenceEqual(["-s","fixture"])) throw new Exception("Wrong ADB target");
        string command=string.Join(" ",args.Skip(2));
        AdbQueries.Add(command);
        if (command=="shell dumpsys window displays") return DisplayDump;
        if (AdbFixtures.TryGetValue(command, out var result)) return result;
        throw new Exception("Unexpected ADB input");
    }
}
