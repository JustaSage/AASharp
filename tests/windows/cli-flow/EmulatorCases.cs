// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    // An in-memory MuMuManager fixture. No child processes, real MAA settings,
    // network, installed managers, Android devices or game operations.
    internal static int EmulatorCases()
    {
        string manager = Path.Combine(Dir,"虚拟 设备","nx_main","MuMuManager.exe");
        string adb = Path.Combine(Path.GetDirectoryName(manager)!, "adb.exe");
        const string package = "com.hypergryph.arknights";
        static Obj Vm(int index, string state, int port = 16416) => new() {
            ["index"]=index.ToString(), ["android_version"]="15.0", ["created_timestamp"]=17000001+index,
            ["is_process_started"]=state!="stopped", ["is_android_started"]=state=="running",
            ["adb_host_ip"]="127.0.0.1", ["adb_port"]=port, ["pid"]=400+index, ["error_code"]=0,
            ["name"]="PRIVATE NAME", ["main_wnd"]="PRIVATE WINDOW"
        };
        static Obj List(params Obj[] rows) => new(rows.Select(row =>
            new KeyValuePair<string, JsonNode?>(Str(row,"index"),row)));
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("MuMu fixture: " + message);
        }
        static void Fails(string code, Func<Obj> operation)
        {
            var result = EmulatorResult(operation);
            Check(!Flag(result,"ok") && Str(result,"code")==code, $"expected {code}, got {Json(result)}");
        }

        var config = new Obj { ["index"]=1, ["client"]="Official" };
        var one = Vm(1,"stopped");
        var data = List(one);
        List<string> calls = [];
        bool launched = false, appStarted = false, installed = true, crash = false, denied = false, flip = false;
        int pauses = 0;
        string Run(string[] args,int seconds)
        {
            var cmd = string.Join(' ',args);
            calls.Add(cmd);
            switch (cmd)
            {
                case "version": return """{"version":"6.6.4.0"}""";
                case "control --help": return "--vmindex -ver, --version launch app";
                case "info -v all": return Json(data);
                case "control -v 1 -ver 15 launch":
                    if (denied) throw new UnauthorizedAccessException();
                    Check(!launched, "duplicate launch");
                    launched = true;
                    return """{"errcode":0}""";
                case "control -v 1 app info -pkg " + package:
                    if (flip) data = List(Vm(1,"running",16510));
                    return Json(new Obj { ["state"]=!installed ? "not_installed" : appStarted ? "running" : "stopped" });
                case "control -v 2 app info -pkg " + package: return """{"state":"not_installed"}""";
                case "control -v 1 app launch -pkg " + package:
                    Check(!appStarted, "duplicate game launch");
                    appStarted = true;
                    return """{"errcode":0}""";
                case "control -v 1 app install -apk fixture.apk":
                    Check(!installed, "overwriting installed package");
                    installed = true;
                    return """{"errcode":0}""";
                default: throw new Exception("unplanned invocation: "+cmd);
            }
        }

        bool Ready(string path, string address)
        {
            Check(path == adb && address == "127.0.0.1:16416", "unexpected endpoint");
            return true;
        }
        HashSet<string> Installed(string path, string address)
        {
            Ready(path,address);
            return installed ? ["Official"] : [];
        }
        void Pause(int milliseconds)
        {
            if (appStarted) return;
            if (!launched) throw new Exception("unexpected sleep");
            pauses++;
            data = List(Vm(1,pauses == 1 ? "starting" : crash ? "stopped" : "running"));
        }
        MuMuProvider ProviderFor(Obj options, Obj? pin=null) =>
            new(manager, options, null, pin, Run, Ready, Installed, Pause);

        var other = new Obj { ["address"]="127.0.0.1:17000", ["adb"]=adb, ["client"]="Official" };
        var conflict = new MuMuProvider(manager,config,other,null,Run,Ready,Installed,Pause);
        Fails("BINDING_CONFLICT", () => conflict.Prepare(true,true,null));
        Check(!calls.Any(c=>c.EndsWith(" launch") || c.Contains(" app ")), "changed another VM before rejecting binding");
        var provider = ProviderFor(config);
        var inventory = provider.Inventory();
        Check(!Json(inventory).Contains("PRIVATE") && Str(inventory["selected"],"state")=="stopped","private inventory or wrong status");
        Fails("MANUAL_START_REQUIRED", () => provider.Prepare(false,false,null));
        Check(!launched && !appStarted && pauses==0, "verify cannot launch");
        denied = true;
        Fails("PERMISSION_DENIED", () => provider.Prepare(true,true,null));
        Check(!launched && pauses==0 && calls.Count(c=>c.EndsWith(" launch"))==1, "retry after permission denied");
        denied = false;
        crash = true;
        Fails("MANUAL_START_REQUIRED", () => provider.Prepare(true,false,null));
        Check(pauses==2 && !appStarted, "process recovered by shell");
        launched = crash = false;
        pauses = 0;
        calls.Clear();
        var target = provider.Prepare(true,true,null);
        Check(launched && appStarted && pauses==2 && Flag(target,"ok") && Str(target,"game")=="installed", "boot stages");
        Check(calls.Count(c=>c.Contains(" launch"))==2,"expected one VM and one app launch");
        provider.Prepare(true,true,null);
        Check(calls.Count(c=>c.Contains(" launch"))==2,"idempotent launch");
        Fails("TARGET_CHANGED", () => provider.Install(target,"fixture.apk"));
        installed = false;
        var missing = provider.Prepare(false,false,null);
        Check(Str(missing,"code")=="GAME_MISSING", "missing package");
        Check(Flag(provider.Install(missing,"fixture.apk"),"ok") && installed, "confirmed package install");
        data["1"]!["created_timestamp"] = 42;
        Fails("TARGET_CHANGED", () => ProviderFor(config,target).Prepare(true,true,null));
        Fails("TARGET_CHANGED", () => ProviderFor(new Obj { ["index"]=1, ["expected_created"]="17000002" })
            .Prepare(true,true,null));
        data = List(Vm(1,"running"));
        flip = true;
        Fails("TARGET_CHANGED", () => provider.Prepare(false,false,null));
        flip = false;

        var generic = ProviderFor(new Obj { ["client"]="Official" });
        data = List(Vm(1,"running"), Vm(2,"stopped",16500));
        calls.Clear();
        Fails("SELECTION_REQUIRED", () => generic.Prepare(true,false,null));
        Check(calls.All(c => c=="info -v all"), "do not boot second instance to break tie");
        data = List(Vm(1,"running"), Vm(2,"running",16500));
        Fails("SELECTION_REQUIRED", () => generic.Prepare(false,false,null));
        Check(calls.All(c => c=="info -v all"), "read-only verify cannot probe other devices");
        Check(Int(generic.Prepare(true,false,null),"index")==1, "unique installed package");
        data = List(Vm(1,"running"), Vm(2,"running"));
        Fails("ENDPOINT_CONFLICT", () => provider.Prepare(true,false,null));
        Check(!Json(generic.Inventory()).Contains("127.0.0.1:"), "conflicting addresses");
        data = List(Vm(2,"running"));
        Fails("INDEX_NOT_FOUND", () => provider.Prepare(true,false,null));
        data = new Obj();
        Fails("NO_INSTANCES", () => generic.Prepare(false,false,null));
        data = List(Vm(1,"running"));
        data["1"]!["adb_host_ip"] = "0.0.0.0";
        Fails("STARTING", () => provider.Prepare(false,false,null));
        data["1"]!["index"]="2";
        Fails("MANAGER_INVALID", () => provider.Inventory());
        Fails("CLIENT_REQUIRED", () => SetGame(new Obj(), "", ["Official","Bilibili"]));
        Check(Str(SetGame(new Obj(),"",["Bilibili"]), "client")=="Bilibili", "single client");
        Check(Str(SetGame(new Obj(),"Official",["Bilibili"]), "game")=="missing", "shared package prefix");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Check(EmulatorWindows.Decode(Encoding.GetEncoding("GB18030").GetBytes("中文"))=="中文", "legacy encoding");
        Check(EmulatorWindows.Decode([0xef,0xbb,0xbf,0x7b,0x7d])=="{}", "UTF-8 BOM");
        Check(!calls.Any(c => c.Contains("driver") || c.Contains("adb ") || c.Contains("shell")), "unexpected command");
        const string cdn="https://ak.hycdn.cn/GzD1CpaWgmSq1wew/80.0/package/1/1/Android/80.0.0_sb09HDzirMNDNcQN/arknights-hg-2801.apk";
        Check(AllowedDistribution(new Uri(OfficialDownload),true,false) &&
            AllowedDistribution(new Uri("https://launcher.hypergryph.com/game/latest/GzD1CpaWgmSq1wew/1/1"),true,false) &&
            AllowedDistribution(new Uri(cdn),true,true) &&
            AllowedDistribution(new Uri("https://a11.gdl.netease.com/MuMu_6.0.6_apinochannel_zh-Hans_1794370631.exe?n=abc"),false,true),
            "publisher redirects");
        foreach (var bad in new[] {
            cdn.Replace("https:", "http:"), cdn.Replace("ak.hycdn.cn", "ak.hycdn.cn.example.org"),
            cdn.Replace("ak.hycdn.cn","127.0.0.1"), cdn.Replace("ak.hycdn.cn","user@ak.hycdn.cn:8080"),
            cdn.Replace("arknights-hg-", "other-"), OfficialDownload
        }) Check(!AllowedDistribution(new Uri(bad),true,true),"unexpected download accepted");
        Check(Str(ProvideGame(target,"ignored.apk"),"code")=="TARGET_CHANGED","cannot overwrite installed game");
        Check(Str(ProvideGame(missing,"relative.apk"),"code")=="APK_UNVERIFIED","relative APK");
        Check(Str(ProvideGame(SetGame(new Obj { ["provider"]="mumu" }, "Bilibili", []),"ignored.apk"),"code")==
            "OFFICIAL_STORE_REQUIRED","unverified publisher");
        static void Reject(Action invalid)
        {
            try { invalid(); }
            catch (InvalidDataException) { return; }
            throw new Exception("accepted invalid APK");
        }
        Reject(()=>OfficialApk.Verify(new MemoryStream(new byte[65537]),package));
        Reject(()=>OfficialApk.SignedDigest(new byte[1024]));
        Reject(()=>OfficialApk.Manifest(new byte[64],package));
        // SHA-256 for 1 MiB + 3 zeroes, a skipped signing block, a 53-byte
        // directory and a 22-byte EOCD with the corrected directory offset.
        const int start=(1<<20)+3, central=start+67;
        using var sample=new MemoryStream(new byte[central+53+22]);
        var hash=OfficialApk.Digest(sample,start,central,new byte[22]);
        Check(Convert.ToHexStringLower(hash)=="aa3d3619ace0a56f3108ab88d5ad909625fae93f6d0e5e422422d13232a8bfe9",
            "APK v2 chunk digest");
        Console.WriteLine("MuMu selection, boot, app management, endpoint drift, sandbox and zero-click fixtures passed");
        return 0;
    }
}
