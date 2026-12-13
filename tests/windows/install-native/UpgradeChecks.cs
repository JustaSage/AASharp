// SPDX-License-Identifier: CC0-1.0
// Opt-in, read-only access to two official archives. Only the test directory
// receives files. No account, network, installer registration or process launch.
using System.IO.Compression;

namespace AASharp;

internal static partial class Cli
{
    static void CheckRollbackReadiness(string home)
    {
        string test=Path.Combine(home,"rollback-check");
        string root=Path.Combine(test,"AASharp"),app=Path.Combine(root,"MAA");
        string source=Path.Combine(test,"old.exe"),update=Path.Combine(test,"new.exe");
        Directory.CreateDirectory(test);
        File.WriteAllText(source,"saved image");
        File.WriteAllText(update,"test update");
        var manager=new NativeInstall(root,test);
        var view=new Obj { ["view"]="rollback" };
        var request=new Obj { ["rollback"]=true };
        var pointer=Path.Combine(root,"current.json");
        Require(Str(manager.Update(view),"code")=="NOT_INSTALLED");
        Require(Flag(manager.Install(new(),source,"0.3.0-preview.9+old"),"ok"));
        Require(Str(manager.Update(view),"code")=="NO_PREVIOUS_VERSION");
        Require(Flag(manager.Install(new() { ["upgrade"]=true },update,"0.3.0-preview.10+new"),"ok"));
        void Check(string code)
        {
            var saved=BinaryHash(pointer);
            var preview=manager.Update(view);
            Require(Str(preview,"code")==code && Flag(preview,"can_rollback")==(code=="ROLLBACK_AVAILABLE"),
                $"Expected {code}, got {Str(preview,"code")}");
            Require(!preview.ToJsonString().Contains("sha256") && !preview.ToJsonString().Contains("+old"));
            if (!Flag(preview,"can_rollback")) Require(Str(manager.Update(request),"code")==code);
            Require(BinaryHash(pointer)==saved,"Check or refusal changed the active version");
        }
        Check("ROLLBACK_AVAILABLE");
        Busy=true;
        try { Check("BUSY"); } finally { Busy=false; }
        using (var held=new Mutex(false,DesktopMutexName)) Check("DESKTOP_RUNNING");
        using (var claim=ClaimPrivateMaa(root))
        {
            Require(claim!=null);
            Check("MAA_INSTALL_BUSY");
        }
        Require(Str(manager.Update(new() { ["view"]="rollback",["rollback"]=true }),"code")=="INVALID_ARGUMENT");
        Directory.CreateDirectory(app);
        Check("MAA_DESTINATION_OCCUPIED");
        foreach (var name in RequiredMaaFiles)
        {
            string file=Path.Combine(app,name);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file,name==RuntimeFile ? """{"runtimeOptions":{"configProperties":{"STARTUP_HOOKS":"libloader"}}}""" : name);
        }
        RecordPrivateMaa(app,app,RequiredMaaFiles);
        string config=Path.Combine(app,RuntimeFile);
        string initial=BinaryHash(config);
        Check("ROLLBACK_MAA_VERSION");
        var record=ReadObject(pointer,128*1024)!;
        var previous=record["previous"]!.AsObject();
        previous["maa_versions"]=new Arr(SupportedMaa);
        previous["bridge_sha256"]=new string('b',64);
        Atomic(pointer,record);
        Check("ROLLBACK_COMPONENT_UNAVAILABLE");
        string missing=ExtensionPath(app,Str(previous,"bridge_sha256"));
        Require(!File.Exists(missing),"The check must not add a bridge");
        Directory.CreateDirectory(Path.GetDirectoryName(missing)!);
        File.WriteAllText(missing,"foreign");
        Check("ROLLBACK_COMPONENT_UNAVAILABLE");
        Require(File.ReadAllText(missing)=="foreign" && BinaryHash(config)==initial);
        previous["bridge_sha256"]=BundledDigest;
        Atomic(pointer,record);
        Check("ROLLBACK_AVAILABLE");
        Require(BinaryHash(config)==initial && !File.Exists(ExtensionPath(app,BundledDigest)));
        var settings=Path.Combine(app,"config","gui.new.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        const string future="v6.23.5";
        string package=$"MAAComponent-OTA-{SupportedMaa}_{future}-win-{WindowsArch}.zip";
        var pending=new Obj { ["Update"]=new Obj { ["Name"]=future, ["UpdatePackage"]=package, ["Other"]="private-value" } };
        Atomic(settings,pending);
        string savedSettings=BinaryHash(settings);
        Check("ROLLBACK_UPDATE_UNVERIFIED"); // Registered but not present.
        File.WriteAllText(Path.Combine(app,package),"test only");
        Check("ROLLBACK_PENDING_UPDATE");
        var next=manager.Update(view);
        Require(Str(next,"pending_maa_version")==future && !JsonSerializer.Serialize(next).Contains("private-value") &&
            !JsonSerializer.Serialize(next).Contains(package) && BinaryHash(settings)==savedSettings);
        File.Move(settings,settings+".bak");
        Check("ROLLBACK_PENDING_UPDATE");
        File.WriteAllText(settings,"""{"Update":{"UpdatePackage":""}}""",Encoding.UTF8);
        Check("ROLLBACK_AVAILABLE"); // A current primary overrides a stale backup.
        File.WriteAllText(settings,"""{"Update":{},"Update":{}}""");
        Check("ROLLBACK_UPDATE_UNVERIFIED");
        Atomic(settings,pending);
        previous["maa_versions"]=new Arr(SupportedMaa,future);
        Atomic(pointer,record);
        Check("ROLLBACK_AVAILABLE");
        Require(Str(manager.Update(view),"pending_maa_version")==future);
        File.AppendAllText(Str(previous,"path"),"modified after preview");
        Check("INVALID_CANDIDATE");
        Require(BinaryHash(config)==initial);
        Console.WriteLine("Local rollback: missing images, mixed MAA, absent bridge, queued update, backup, busy desktop and changed target passed.");
    }

    static void CheckOfficialUpgrade(string home,string directory)
    {
        FileStream Open(string version)
        {
            var asset=MaaAsset(WindowsArch,version);
            string path=Path.Combine(directory,$"MAA-{version}-win-{WindowsArch}.zip");
            Require(IsRegularLocal(path) && new FileInfo(path).Length==asset.Size,"Expected official ZIPs for this architecture");
            var file=File.OpenRead(path);
            try { Require(BinaryHash(path)==asset.Hash,"ZIP digest mismatch"); return file; }
            catch { file.Dispose(); throw; }
        }

        using var old=Open(PreviousMaa);
        using var current=Open(SupportedMaa);
        using var package=new ZipArchive(current,ZipArchiveMode.Read);
        string root=Path.Combine(home,"upgrade","AASharp"),folder=Path.Combine(root,"MAA");
        Directory.CreateDirectory(folder);
        var names=UnpackMaa(old,folder);
        RecordPrivateMaa(folder,folder,names);
        string marker=Path.Combine(folder,MaaOwner),manifest=Path.Combine(folder,MaaFiles);
        var origin=ReadObject(marker,16384)!;
        origin["version"]=PreviousMaa;
        origin["archive_sha256"]=MaaAsset(WindowsArch,PreviousMaa).Hash;
        Atomic(marker,origin);
        string markerHash=BinaryHash(marker),manifestHash=BinaryHash(manifest);
        void Verify(string expected,bool loaded)
        {
            var result=InspectPrivateMaa(folder);
            Require(Flag(result,"registered") && Str(result,"version")==expected && Flag(result,"auto_load")==loaded &&
                Str(result,"sha256")==MaaAsset(WindowsArch,expected).Hash,result.ToJsonString());
            Require(BinaryHash(marker)==markerHash && BinaryHash(manifest)==manifestHash,"Reading an install changed its receipt");
        }
        void RejectMixed()
        {
            Require(!Flag(InspectPrivateMaa(folder),"ok") && !RemovePrivateMaa(root) &&
                File.Exists(Path.Combine(folder,"MAA.exe")),"Mixed or unknown program files were accepted");
        }
        void Replace(string name)
        {
            string path=Path.Combine(folder,name);
            Require(SafePrivateName(name) && IsRegularLocal(path));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            package.GetEntry(name)!.ExtractToFile(path,true);
        }
        Verify(PreviousMaa,false);
        using (var change=ChangeRuntime(folder,folder,BundledDigest)) change!.Commit();
        Verify(PreviousMaa,true);
        var pins=MaaUpgrade.Value;
        Replace("MAA.Updater.exe");
        RejectMixed();
        Replace("MAA.exe");
        RejectMixed();
        foreach (var (name,_) in pins.Program) Replace(name);
        RejectMixed(); // An old mandatory task table with new program files.
        foreach (var (name,_) in pins.Resources) Replace(name);
        Verify(SupportedMaa,true);
        File.Delete(Path.Combine(folder,"MAA.Updater.exe"));
        RejectMixed();
        Replace("MAA.Updater.exe");
        File.AppendAllText(Path.Combine(folder,"MaaUtils.dll"),"modified");
        RejectMixed();
        Replace("MaaUtils.dll");
        var runtime=Path.Combine(folder,RuntimeFile);
        var managed=File.ReadAllBytes(runtime);
        File.AppendAllText(runtime," ");
        RejectMixed();
        Replace(RuntimeFile);
        Verify(SupportedMaa,false);
        File.WriteAllBytes(runtime,managed);
        var local=new[]{"config/custom.json","debug/notes.txt","resource/version.json","personal.txt"};
        foreach (var name in local)
        {
            string path=Path.Combine(folder,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,"preserved");
        }
        Verify(SupportedMaa,true);
        Require(RemovePrivateMaa(root) && !Directory.Exists(folder),"Could not remove an updated install");
        string saved=Directory.EnumerateDirectories(Path.Combine(root,"backups"),"MAA-*").Single();
        Require(local.All(k=>File.ReadAllText(Path.Combine(saved,k))=="preserved"),"Did not preserve user files");
        Require(!File.Exists(Path.Combine(saved,RuntimeFile)) && !Directory.Exists(Path.Combine(saved,ExtensionFolder)) &&
            pins.Program.Concat(pins.Resources).All(kv=>local.Contains(kv.Key) || !File.Exists(Path.Combine(saved,kv.Key))),
            "Unmodified update files left in backup");
        Console.WriteLine($"Verified {PreviousMaa} -> {SupportedMaa} on {WindowsArch}, {pins.Program.Count} program and " +
            $"{pins.Resources.Count} resource files, mixed states rejected, receipts unchanged, local data preserved.");
    }
}
