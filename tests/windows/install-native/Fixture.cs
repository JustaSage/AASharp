// SPDX-License-Identifier: CC0-1.0
// A private application hive and temporary files. No user registry or real installation.
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text.RegularExpressions;
global using System.Diagnostics;
global using Obj = System.Text.Json.Nodes.JsonObject;
global using Arr = System.Text.Json.Nodes.JsonArray;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AASharp;

internal static partial class Cli
{
    static string Home => throw new InvalidOperationException("Access to real install forbidden");
    static string Self => "external-fixture-only.exe";
    static string BuildVersion => "test";
    static string DesktopMutexName => @"Local\AASharp-Fixture-" + Environment.ProcessId;
    static bool Busy;
    static bool Active() => Busy;
    static IDisposable Lock() => new MemoryStream();
    static IDisposable FileLock(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return File.Open(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    static Obj? ReadObject(string file,int limit) => JsonNode.Parse(File.ReadAllBytes(file))?.AsObject();
    static bool FailNextCommit;
    static void Atomic(string file,JsonNode node)
    {
        if (FailNextCommit && Path.GetFileName(file)=="current.json")
        {
            FailNextCommit=false;
            throw new IOException("Simulated pointer write failure");
        }
        File.WriteAllText(file,node.ToJsonString());
    }
    static string Str(JsonNode? node,string key,string fallback="") => node?[key]?.GetValue<string>() ?? fallback;
    static bool Flag(JsonNode? node,string key,bool fallback=false) => node?[key]?.GetValue<bool>() ?? fallback;
    static int Int(JsonNode? node,string key,int fallback=0) => node?[key]?.GetValue<int>() ?? fallback;
    static void Require([DoesNotReturnIf(false)] bool condition,string message="assertion failed")
    { if (!condition) throw new InvalidOperationException(message); }

    static void Reject<T>(Action action) where T: Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new Exception("did not reject " + typeof(T).Name);
    }

    static void CheckManifest()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        string rev = new string('c',40);
        var payload = new Obj { ["schema"]=1, ["arch"]=WindowsArch, ["tag"]="v0.3.0-preview.2",
            ["version"]="0.3.0-preview.2+" + rev, ["sequence"]=2, ["size"]=1234, ["source"]=rev, ["sha256"]=new string('a',64) };
        var data = JsonSerializer.SerializeToUtf8Bytes(payload);
        var signature = key.SignData(data,HashAlgorithmName.SHA256);
        byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(new
            {payload=Convert.ToBase64String(data),signature=Convert.ToBase64String(signature)});
        Require(Str(NativeInstall.CheckSignature(Encode(),pub),"arch")==WindowsArch);
        signature[2] ^= 1;
        Reject<CryptographicException>(()=> NativeInstall.CheckSignature(Encode(),pub));
        payload["arch"]="fake";
        data=JsonSerializer.SerializeToUtf8Bytes(payload);
        signature=key.SignData(data,HashAlgorithmName.SHA256);
        Reject<InvalidDataException>(()=> NativeInstall.CheckSignature(Encode(),pub));
    }

    static void CheckArchive(string home)
    {
        var bytes = "private fixture"u8.ToArray();
        var hash=Convert.ToHexStringLower(SHA256.HashData(bytes));
        CopyVerified(new MemoryStream(bytes),Stream.Null,bytes.Length,hash);
        Reject<InvalidDataException>(()=>CopyVerified(new MemoryStream(bytes),Stream.Null,bytes.Length+1,hash));
        Reject<InvalidDataException>(()=>CopyVerified(new MemoryStream(bytes),Stream.Null,bytes.Length-1,hash));
        Reject<InvalidDataException>(()=>CopyVerified(new MemoryStream(bytes),Stream.Null,bytes.Length,"bad"));
        using var source=new MemoryStream();
        using(var zip = new ZipArchive(source,ZipArchiveMode.Create,true))
        {
            zip.CreateEntry("empty/");
            foreach(var name in RequiredMaaFiles) { using var file=zip.CreateEntry(name).Open(); file.Write(bytes); }
        }
        string folder=Path.Combine(home,"maa");
        var observed=new List<int>();
        var files=UnpackMaa(source,folder,(done,total)=>{
            Require(total==RequiredMaaFiles.Length);
            observed.Add(done);
        });
        Require(observed.SequenceEqual(Enumerable.Range(0,files.Length+1)) && Directory.Exists(Path.Combine(folder,"empty")));
        Require(CompleteMaa(folder));
        Reject<IOException>(()=>UnpackMaa(source,folder));
        Require(File.ReadAllBytes(Path.Combine(folder,"MAA.exe")).SequenceEqual(bytes));
        source.Position=0;
        using(var zip=new ZipArchive(source,ZipArchiveMode.Update,true))
            zip.CreateEntry("../escaping");
        Reject<InvalidDataException>(()=>UnpackMaa(source,Path.Combine(home,"bad")));
        Require(!File.Exists(Path.Combine(home,"escaping")) && !Path.Exists(Path.Combine(home,"bad")));
        Require(MaaAsset("arm64").Size==291035052 && MaaAsset("x64").Size==295663568);
        Require(MaaAsset("arm64",PreviousMaa).Size==290900107 && MaaAsset("x64",PreviousMaa).Size==295536298);
    }

    static void CheckPrivateMaa(string home)
    {
        string root=Path.Combine(home,"private","AASharp");
        string dest=Path.Combine(root,"MAA");
        string exe=Path.Combine(dest,"MAA.exe");
        string external=Path.Combine(home,"external");
        string[] files=[..RequiredMaaFiles,"resource/optional.bin","config/profile.json"];
        static void Write(string dir,string name,string text)
        {
            string path=Path.Combine(dir,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,text);
        }
        void Populate(string folder)
        {
            foreach (var name in files) Write(folder,name,"original "+name);
        }
        Populate(external);
        Directory.CreateDirectory(root);
        using (var claim=ClaimPrivateMaa(root))
        {
            Require(claim!=null);
            Require(Str(ProvisionPrivateMaa(dest,true,Path.Combine(home,"no.zip")),"code")=="MAA_INSTALL_BUSY");
        }
        Require(!File.Exists(Path.Combine(root,".maa-install.claim")));
        // Only this short-lived process sees the fake inherited location.
        string? old=Environment.GetEnvironmentVariable("MAA_GUI_EXE");
        try
        {
            Environment.SetEnvironmentVariable("MAA_GUI_EXE",Path.Combine(external,"MAA.exe"));
            Require(PrivateAppPath(dest)==null && Str(InspectPrivateMaa(dest),"state")=="missing");
            Require(RemovePrivateMaa(root) && File.Exists(Path.Combine(external,"MAA.exe")));
        }
        finally { Environment.SetEnvironmentVariable("MAA_GUI_EXE",old); }
        Populate(dest);
        Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root) && File.Exists(exe));
        RecordPrivateMaa(dest,dest,files);
        Require(PrivateAppPath(dest)==exe && Flag(InspectPrivateMaa(dest),"registered"));
        var alias=Path.Combine(dest,"config","linked");
        bool linked=false;
        try { Directory.CreateSymbolicLink(alias,external); linked=true; }
        catch (UnauthorizedAccessException) { /* Developer mode is optional. */ }
        catch (IOException ex) when ((ex.HResult&0xffff)==1314) { }
        if (linked)
        {
            Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root));
            Directory.Delete(alias,false);
            Require(File.Exists(Path.Combine(external,"MAA.exe")));
        }
        string marker=Path.Combine(dest,MaaOwner),list=Path.Combine(dest,MaaFiles);
        var owner=ReadObject(marker,16384)!;
        Require(Str(InspectPrivateMaa(dest),"version")==SupportedMaa);
        var legacy=owner.DeepClone().AsObject();
        legacy["version"]=PreviousMaa;
        Atomic(marker,legacy);
        Require(!Flag(InspectPrivateMaa(dest),"ok"),"version must match the original official package");
        legacy["archive_sha256"]=MaaAsset(WindowsArch,PreviousMaa).Hash;
        Atomic(marker,legacy);
        var legacyInfo=InspectPrivateMaa(dest);
        Require(Flag(legacyInfo,"registered") && Str(legacyInfo,"version")==PreviousMaa &&
            Str(legacyInfo,"sha256")==MaaAsset(WindowsArch,PreviousMaa).Hash,"a recognized old install keeps its own identity");
        legacy["version"]="v6.23.0";
        Atomic(marker,legacy);
        Require(!Flag(InspectPrivateMaa(dest),"ok"),"unverified releases stay untouched");
        Atomic(marker,owner);
        var changed=owner.DeepClone().AsObject();
        changed["directory"]=external;
        Atomic(marker,changed);
        Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root));
        Atomic(marker,owner);
        var manifest=File.ReadAllBytes(list);
        File.AppendAllText(list," ");
        Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root));
        File.WriteAllBytes(list,manifest);
        Write(dest,"MaaCore.dll","replacement");
        Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root) && File.Exists(exe));
        Write(dest,"MaaCore.dll","original MaaCore.dll");
        File.Delete(Path.Combine(dest,"MAA.dll"));
        Require(!Flag(InspectPrivateMaa(dest),"ok") && !RemovePrivateMaa(root));
        Write(dest,"MAA.dll","original MAA.dll");
        using (File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.Read))
            Require(!RemovePrivateMaa(root) && File.Exists(exe));
        Write(dest,"resource/optional.bin","user changed");
        Write(dest,"config/personal.json","keep");
        Write(dest,"notes.txt","user notes");
        Require(RemovePrivateMaa(root) && !Directory.Exists(dest));
        string saved=Directory.EnumerateDirectories(Path.Combine(root,"backups"),"MAA-*").Single();
        Require(!File.Exists(Path.Combine(saved,"MAA.exe")) && !File.Exists(Path.Combine(saved,"MaaCore.dll")));
        Require(File.ReadAllText(Path.Combine(saved,"config","profile.json"))=="original config/profile.json");
        Require(File.ReadAllText(Path.Combine(saved,"config","personal.json"))=="keep");
        Require(File.ReadAllText(Path.Combine(saved,"resource","optional.bin"))=="user changed");
        Require(File.ReadAllText(Path.Combine(saved,"notes.txt"))=="user notes");
        Require(PrivateAppPath(dest)==null && RemovePrivateMaa(root));
        Populate(dest);
        RecordPrivateMaa(dest,dest,files);
        Require(!File.Exists(Path.Combine(dest,"config","personal.json")));
        Require(File.ReadAllText(Path.Combine(external,"MAA.exe"))=="original MAA.exe");
    }

    [DllImport("advapi32.dll",EntryPoint="RegLoadAppKeyW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int LoadHive(string file,out SafeRegistryHandle handle,int access,int options,int reserved);

    static void CheckLegacy(string parent,string source,RegistryKey hive,bool userEdited)
    {
        string home=Path.Combine(parent,userEdited?"legacy edited":"legacy clean");
        string bin=Directory.CreateDirectory(Path.Combine(home,".local","bin")).FullName;
        string legacy=Path.Combine(bin,"aa#.exe"),other=Path.Combine(bin,"other.exe");
        File.WriteAllText(legacy,"previous AA#");
        File.WriteAllText(other,"unrelated command");
        string oldHash=BinaryHash(legacy);
        string data=Path.Combine(home,".maa-skill");
        string record=Path.Combine(Directory.CreateDirectory(Path.Combine(data,"managed")).FullName,"cli.json");
        string backups=Path.Combine(data,"backups");
        string root=Path.Combine(home,"apps","AASharp");
        var manager=new NativeInstall(root,home,hive,Path.Combine(home,"menu"));
        var request=new Obj { ["migrate"]=true };
        var trusted=new Obj { ["state"]="installed", ["runtime"]="dotnet-single-file", ["path"]=legacy, ["sha256"]=oldHash };
        Obj Install()=>manager.Install(request,source,"0.3.0-preview.1");
        void RejectUntrusted()
        {
            Reject<InvalidOperationException>(()=>Install());
            Require(BinaryHash(legacy)==oldHash && File.ReadAllText(other)=="unrelated command");
            Require(!File.Exists(Path.Combine(root,"current.json")));
        }
        if (!userEdited)
        {
            RejectUntrusted(); // An existing command with no ownership record is not AA#'s to replace.
            foreach (var (field,value) in new[]{("state","pending"),("runtime","other"),("path",other),("sha256",BinaryHash(source))})
            {
                var invalid=trusted.DeepClone().AsObject();
                invalid[field]=value;
                Atomic(record,invalid);
                RejectUntrusted();
                Require(JsonNode.DeepEquals(ReadObject(record,0),invalid));
            }
        }
        Atomic(record,trusted);
        var result=Install();
        Require(Flag(result,"ok") && Flag(result,"legacy_command"));
        Require(BinaryHash(legacy)==BinaryHash(source) && BinaryHash(Str(result,"path"))==BinaryHash(source));
        string backup=Directory.EnumerateFiles(backups,"*",SearchOption.AllDirectories).Single(file=>BinaryHash(file)==oldHash);
        var backupRecord=Path.Combine(Path.GetDirectoryName(backup)!,"cli.json");
        Require(JsonNode.DeepEquals(ReadObject(backupRecord,0),trusted));
        Require(!Directory.EnumerateFiles(bin).Any(file=>BinaryHash(file)==oldHash));
        if (!userEdited)
        {
            var upgrade=Path.Combine(home,"upgrade.exe");
            File.WriteAllText(upgrade,"next build");
            var update=new Obj{["upgrade"]=true};
            const string release="0.3.0-preview.2+fixture";
            string pointer=Path.Combine(root,"current.json");
            string link=Path.Combine(home,"menu","AA#.lnk");
            string installed=Str(result,"path");
            NativeInstall.CreateShortcut(link,installed,"desktop");
            var current=ReadObject(pointer,0)!;
            string oldLink=BinaryHash(link);
            current["shortcut_sha256"]=oldLink;
            Atomic(pointer,current);
            using var run=hive.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            run.SetValue("AASharp",$"\"{installed}\" desktop --tray");
            void CheckEntries(string exe,string display)
            {
                using var app=hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\JustaSage.AASharp");
                Require(app?.GetValue("DisplayVersion") as string==display);
                Require(app?.GetValue("UninstallString") as string==$"\"{exe}\" uninstall");
                Require(app?.GetValue("QuietUninstallString") as string==$"\"{exe}\" uninstall --quiet");
                Require(run.GetValue("AASharp") as string==$"\"{exe}\" desktop --tray");
            }
            Obj Upgrade()=>manager.Install(update,upgrade,release);
            Require(Str(manager.PreviewLocalUpgrade(source,"0.3.0-preview.1"),"state")=="current");
            Require(Str(manager.PreviewLocalUpgrade(upgrade,release),"state")=="upgrade_available");
            using (var desktop=new Mutex(false,DesktopMutexName))
            {
                Require(Str(manager.Install(update,source,"0.3.0-preview.1"),"state")=="current");
                Require(Str(manager.Install(update,upgrade,"0.3.0-preview.1+other"),"version_relation")=="same");
                Require(Str(Upgrade(),"code")=="DESKTOP_RUNNING");
            }
            Busy=true;
            Require(Str(Upgrade(),"code")=="BUSY");
            Busy=false;
            var newer=manager.Install(new Obj(),upgrade,release);
            Require(Str(newer,"code")=="VERSION_CONFLICT" && Str(newer,"next_action")=="install_upgrade" &&
                Str(newer,"version_relation")=="newer" && Str(newer,"candidate_version")=="0.3.0-preview.2");
            var same=manager.Install(update,upgrade,"0.3.0-preview.1+other");
            Require(Str(same,"code")=="VERSION_CONFLICT" && Str(same,"next_action")=="use_installed" &&
                Str(same,"version_relation")=="same" && !same.ToJsonString().Contains("other"));
            var invalid=manager.Install(update,upgrade,"bad SECRET");
            Require(Str(invalid,"version_relation")=="unknown" && Str(invalid,"next_action")=="check_installation" &&
                !invalid.ContainsKey("candidate_version") && !invalid.ToJsonString().Contains("SECRET"));
            Require(JsonNode.DeepEquals(ReadObject(pointer,0),current) && BinaryHash(link)==oldLink);
            Require(NativeInstall.UpgradeConflict("0.3.0-preview.9","0.3.0-preview.10+sha",true)==null);
            Require(NativeInstall.UpgradeConflict("0.3.0-preview.10","0.3.0",true)==null);
            Require(Str(NativeInstall.UpgradeConflict("0.3.0","0.3.0-preview.10",true),"version_relation")=="older");
            FailNextCommit=true;
            Reject<IOException>(()=>Upgrade());
            Require(!FailNextCommit && JsonNode.DeepEquals(ReadObject(pointer,0),current));
            Require(BinaryHash(legacy)==BinaryHash(source) && BinaryHash(link)==oldLink);
            Require(!Directory.Exists(Path.Combine(root,"versions",BinaryHash(upgrade))));
            CheckEntries(installed,"0.3.0-preview.1");
            var upgraded=Upgrade();
            Require(Str(upgraded,"state")=="updated" && Flag(upgraded,"legacy_command"));
            Require(BinaryHash(legacy)==BinaryHash(upgrade) && BinaryHash(link)!=oldLink);
            CheckEntries(Str(upgraded,"path"),"0.3.0-preview.2");
            Require(Str(Upgrade(),"state")=="current");
            var older=manager.Install(update,source,"0.3.0-preview.1");
            Require(Str(older,"code")=="VERSION_CONFLICT" && Str(older,"version_relation")=="older" &&
                Str(older,"installed_version")=="0.3.0-preview.2" && Str(older,"next_action")=="use_installed");
            Require(Str(manager.Update(new Obj{["rollback"]=true}),"state")=="rolled_back" && BinaryHash(legacy)==BinaryHash(source));
            CheckEntries(installed,"0.3.0-preview.1");
        }
        if (userEdited)
        {
            File.WriteAllText(legacy,"user replacement");
            string upgrade=Path.Combine(home,"upgrade.exe");
            File.WriteAllText(upgrade,"new build");
            Reject<InvalidOperationException>(()=>manager.Install(new Obj{["upgrade"]=true},upgrade,"0.3.0-preview.2"));
            Require(Str(manager.Inspect(new()),"path")==Str(result,"path") && File.ReadAllText(legacy)=="user replacement");
        }
        Require(Str(manager.Uninstall(new()),"state")=="uninstalled");
        Require(userEdited ? File.ReadAllText(legacy)=="user replacement" : !File.Exists(legacy));
        Require(BinaryHash(backup)==oldHash && File.ReadAllText(other)=="unrelated command");
        Require(JsonNode.DeepEquals(ReadObject(backupRecord,0),trusted));
    }

    static void CheckWindows(string home,string source)
    {
        const string uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\JustaSage.AASharp";
        const string startup = @"Software\Microsoft\Windows\CurrentVersion\Run";
        int status=LoadHive(Path.Combine(home,"test.hiv"),out var handle,0xf003f,1,0);
        Require(status==0,"Private test hive unavailable: "+status);
        using var hive=RegistryKey.FromHandle(handle);
        string menu=Path.Combine(home,"isolated menu"),link=Path.Combine(menu,"AA#.lnk");
        var root=Path.Combine(home,"apps","AASharp");
        var manager=new NativeInstall(root,home,hive,menu);
        using var env=hive.CreateSubKey("Environment");
        string? RawPath()=>env.GetValue("Path",null,RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        var request=new Obj { ["terminal"]=true };
        string original=$"%TEMP%\\AA-testing-{Guid.NewGuid():N};;\"{home}\";";
        env.SetValue("Path",original,RegistryValueKind.ExpandString);
        var first=manager.Install(new Obj(),source,"0.3.0-preview.1");
        string path=Str(first,"path");
        Require(Flag(first,"ok") && File.Exists(link) && RawPath()==original);
        var terminal=manager.Install(request,source,"0.3.0-preview.1");
        string folder=Path.GetDirectoryName(path)!;
        Require(Str(terminal,"terminal_state")=="registered" && RawPath()==original+";"+folder);
        Require(Flag(manager.Install(request,source,"0.3.0-preview.1"),"ok") && RawPath()==original+";"+folder);
        string tail=$";;{home}\\extra";
        env.SetValue("Path",RawPath()+tail,RegistryValueKind.ExpandString);
        using (var key=hive.OpenSubKey(uninstall))
        {
            Require(key?.GetValue("UninstallString") as string == $"\"{path}\" uninstall");
            Require(key?.GetValue("QuietUninstallString") as string == $"\"{path}\" uninstall --quiet");
        }
        using var run=hive.CreateSubKey(startup);
        run.SetValue("AASharp",$"\"{path}\" desktop --tray");
        run.SetValue("Other","keep");
        string replacement=Path.Combine(home,"verified-update.exe");
        File.WriteAllText(replacement,"mock upgrade");
        var active=ReadObject(Path.Combine(root,"current.json"),0)!;
        var newer=manager.Stage(replacement,BinaryHash(replacement),"0.3.1",2);
        Require(Str(manager.Activate(active,newer,false),"state")=="updated");
        string updated=Str(newer,"path");
        Require(RawPath()==original+";"+Path.GetDirectoryName(updated)+tail);
        Require(run.GetValue("AASharp") as string==$"\"{updated}\" desktop --tray");
        using (var key=hive.OpenSubKey(uninstall))
            Require(key?.GetValue("UninstallString") as string==$"\"{updated}\" uninstall");
        Require(Str(manager.Update(new Obj { ["rollback"]=true }),"state")=="rolled_back");
        Require(RawPath()==original+";"+folder+tail);
        Require(run.GetValue("AASharp") as string==$"\"{path}\" desktop --tray");
        Require(Str(manager.Uninstall(new Obj { ["quiet"]=true }),"state")=="uninstalled");
        Require(!File.Exists(link) && !File.Exists(path) && !File.Exists(updated) && hive.OpenSubKey(uninstall)==null);
        Require(run.GetValue("AASharp")==null && run.GetValue("Other") as string=="keep");
        Require(RawPath()==original+tail && env.GetValueKind("Path")==RegistryValueKind.ExpandString);
        string external=Directory.CreateDirectory(Path.Combine(home,"other bin")).FullName;
        File.WriteAllText(Path.Combine(external,"aa#.cmd"),"mock");
        env.SetValue("Path",external,RegistryValueKind.String);
        Require(Str(manager.Install(request,source,"test"),"terminal_state")=="conflict" && RawPath()==external);
        Require(Flag(manager.Uninstall(new()),"ok") && RawPath()==external);
        env.SetValue("Path",original,RegistryValueKind.String);
        Require(Str(manager.Install(request,source,"test"),"terminal_state")=="registered");
        Require(env.GetValueKind("Path")==RegistryValueKind.String);
        string edited=RawPath()+";"+folder;
        env.SetValue("Path",edited,RegistryValueKind.String);
        Require(Flag(manager.Uninstall(new()),"ok") && RawPath()==edited);
        env.DeleteValue("Path");
        Require(Str(manager.Install(request,source,"test"),"terminal_state")=="registered" && RawPath()==folder);
        Require(Flag(manager.Uninstall(new()),"ok") && RawPath()==null);
        env.SetValue("Path",new[]{external},RegistryValueKind.MultiString);
        Require(Str(manager.Install(request,source,"test"),"terminal_state")=="unavailable");
        Require(Flag(manager.Uninstall(new()),"ok") && env.GetValue("Path") is string[] values && values.Single()==external);
        env.SetValue("Path","",RegistryValueKind.String);
        Require(Str(manager.Install(request,source,"test"),"terminal_state")=="registered");
        env.SetValue("Path",folder+";"+external,RegistryValueKind.String);
        active=ReadObject(Path.Combine(root,"current.json"),0)!;
        newer=manager.Stage(replacement,BinaryHash(replacement),"0.3.1",2);
        Require(Str(manager.Activate(active,newer,false),"terminal_state")=="conflict");
        Require(RawPath()==external && Flag(manager.Uninstall(new()),"ok") && RawPath()==external);
        CheckLegacy(home,source,hive,userEdited:false);
        CheckLegacy(home,source,hive,userEdited:true);
    }

    // Opt-in: read only an official ZIP, never run the extracted application.
    static void CheckOfficialArchive(string home,string archive,bool resume=false)
    {
        string root=Path.Combine(home,"official","AASharp"),dest=Path.Combine(root,"MAA");
        Require(IsRegularLocal(archive) && File.Exists(archive),"Expected an absolute local ZIP path");
        var asset=MaaAsset(WindowsArch);
        Require(new FileInfo(archive).Length==asset.Size && BinaryHash(archive)==asset.Hash,"Wrong archive digest");
        Console.WriteLine($"Verified {WindowsArch} ZIP: {asset.Size} bytes, SHA-256 {asset.Hash}");
        var elapsed=Stopwatch.StartNew();
        var result=resume ? ResumeOfficialArchive(root,dest,archive,asset) : CheckLocalArchive(root,dest,archive,asset);
        Require(Flag(result,"ok") && Str(result,"state")=="installed",result.ToJsonString());
        string exe=Path.Combine(dest,"MAA.exe");
        var info=FileVersionInfo.GetVersionInfo(exe);
        Console.WriteLine($"Extracted {info.ProductName} {info.ProductVersion} in {elapsed.Elapsed.TotalSeconds:F2}s.");
        Require(Str(result,"path")==exe && Flag(result,"registered") && Str(result,"sha256")==asset.Hash);
        elapsed.Restart();
        Require(PrivateAppPath(dest)==exe);
        Console.WriteLine($"Verified private binding in {elapsed.Elapsed.TotalMilliseconds:F0}ms.");
        elapsed.Restart();
        Parallel.For(0,4,_=>Require(PrivateAppPath(dest)==exe));
        Require(Str(ProvisionPrivateMaa(dest,false,null),"state")=="registered");
        Require(Str(ProvisionPrivateMaa(dest,true,archive),"state")=="registered");
        CheckStartup(dest);
        Console.WriteLine($"Concurrent reads, inventory and idempotent recheck in {elapsed.Elapsed.TotalSeconds:F2}s.");
        Directory.CreateDirectory(Path.Combine(dest,"config"));
        File.WriteAllText(Path.Combine(dest,"config","private-fixture.txt"),"preserved");
        elapsed.Restart();
        Require(RemovePrivateMaa(root) && !Directory.Exists(dest));
        string saved=Directory.EnumerateDirectories(Path.Combine(root,"backups"),"MAA-*").Single();
        Require(File.ReadAllText(Path.Combine(saved,"config","private-fixture.txt"))=="preserved");
        Require(!Directory.EnumerateFiles(saved,"*.exe",SearchOption.AllDirectories).Any());
        Require(!File.Exists(Path.Combine(saved,RuntimeFile)) && !Directory.Exists(Path.Combine(saved,ExtensionFolder)));
        Require(Str(ProvisionPrivateMaa(dest,false,null),"state")=="missing" && BinaryHash(archive)==asset.Hash);
        Console.WriteLine($"Removed official programs and verified preserved fixture data in {elapsed.Elapsed.TotalSeconds:F2}s.");
    }

    static void CheckStartup(string folder)
    {
        string config=Path.Combine(folder,RuntimeFile);
        byte[] original=File.ReadAllBytes(config);
        string extension=ExtensionPath(folder,BundledDigest);
        Require(!Flag(InspectPrivateMaa(folder),"auto_load"));
        using (var edit=ChangeRuntime(folder,folder,BundledDigest))
        {
            Require(Flag(InspectPrivateMaa(folder),"auto_load") && BinaryHash(extension)==BundledDigest);
            Require(ChangeRuntime(folder,folder,BundledDigest)==null);
        }
        Require(!File.Exists(extension) && File.ReadAllBytes(config).AsSpan().SequenceEqual(original));
        using (var edit=ChangeRuntime(folder,folder,BundledDigest)) edit!.Commit();
        var current=File.ReadAllBytes(config);
        Require(Str(JsonNode.Parse(current)!["runtimeOptions"]!["configProperties"],"STARTUP_HOOKS")=="libloader;"+extension);
        File.AppendAllText(config," ");
        Require(!Flag(InspectPrivateMaa(folder),"ok"));
        Reject<InvalidOperationException>(()=>ChangeRuntime(folder,folder,""));
        File.WriteAllBytes(config,current);
        File.WriteAllText(extension,"foreign bytes");
        Require(!Flag(InspectPrivateMaa(folder),"auto_load"));
        Reject<InvalidOperationException>(()=>ChangeRuntime(folder,folder,BundledDigest));
        Require(File.ReadAllText(extension)=="foreign bytes");
        File.Delete(extension);
        using (var edit=ChangeRuntime(folder,folder,BundledDigest)) edit?.Commit();
        Require(Flag(InspectPrivateMaa(folder),"auto_load"));
        using (var edit=ChangeRuntime(folder,folder,"")) edit!.Commit();
        Require(!File.Exists(extension) && File.ReadAllBytes(config).AsSpan().SequenceEqual(original));
        using (var edit=ChangeRuntime(folder,folder,BundledDigest)) edit!.Commit();
        Console.WriteLine("Verified stock loader, auto-load, rollback, tampering refusal and missing component recovery.");
    }

    // Check the complete installed bytes against the embedded document.
    // check_skill_client.ps1 exercises the actual template, including stdin.
    static void CheckBundledGuide(string path)
    {
        using var input=typeof(Cli).Assembly.GetManifestResourceStream("AA.Skill.md")
            ?? throw new InvalidDataException("Missing embedded skill.");
        using var reader=new StreamReader(input,new UTF8Encoding(false,true));
        string expected=reader.ReadToEnd().ReplaceLineEndings("\n");
        Require(File.ReadAllBytes(path).SequenceEqual(Encoding.UTF8.GetBytes(expected)));
        Require(expected.Contains("maa_setup") && expected.Contains("maa_verify") &&
            expected.Contains("maa_desktop_status") && !expected.Contains("scripts/"));
    }

    static void CheckDoubaoIntegration(string stage,string source)
    {
        string home=Path.Combine(stage,"isolated-user");
        var manager=new NativeInstall(Path.Combine(home,"program"),home);
        string folder=Path.Combine(home,"Doubao","skills","maa-arknights-assistant");
        string file=Path.Combine(folder,"SKILL.md");
        Obj Install()=>manager.Install(new Obj(),source,"0.3.0-preview.5");
        Require(Flag(Install(),"ok") && !Directory.Exists(Path.Combine(home,"Doubao")));
        Directory.CreateDirectory(Path.Combine(home,"Doubao","skills"));
        Require(Str(Install(),"doubao_skill")=="matched");
        Require(Directory.GetFiles(folder).Length==1);
        CheckBundledGuide(file);
        Require(Flag(manager.Uninstall(new Obj()),"ok") && !Directory.Exists(folder));

        string PreviousGuide() => """
            ---
            name: maa-arknights-assistant
            description: 通过本机 AA# 协助安装、验证和操作明日方舟 MAA 桌面版，支持日常、账号轮换、查询与停止。
            ---

            # AA# for Windows

            只使用已授权的 AA# MCP 工具。缺少 MCP 连接时说明需要启用 AA# 接入，等待连接恢复。不要自行探测环境或绕过权限拒绝。

            用 maa_catalog 查看可用操作，maa_docs 查询手册。安装和补齐使用 maa_setup，按返回的状态接续。只读检查用 maa_inventory、maa_verify 和 maa_doctor。安装验收不启动任务，登录由玩家本人完成。

            仅在玩家明确要求任务后才用 maa_plan 预览，再对同一目标调用 maa_start。核对客户端、设备、消费权限和账号范围。仅按明确授权使用药剂、源石或仓库物品。任务中断先查 maa_status 或 maa_wait_event，禁止重复提交。玩家要求停止时用 maa_stop。不要在聊天中展示登录凭据、验证码和个人截图。
            """ + "\n";

        Directory.CreateDirectory(folder);
        string extra=Path.Combine(folder,"personal-note.txt");
        File.WriteAllText(extra,"keep");
        File.WriteAllText(file,PreviousGuide().ReplaceLineEndings("\r\n"));
        var original=File.ReadAllBytes(file);
        FailNextCommit=true;
        Reject<IOException>(()=>Install());
        Require(original.SequenceEqual(File.ReadAllBytes(file)) && Directory.GetFiles(folder).Length==2);
        Require(Str(Install(),"doubao_skill")=="matched" && File.ReadAllText(file).Contains("maa_confirm_agreement"));
        Require(Flag(manager.Uninstall(new Obj()),"ok") && !File.Exists(file) && File.ReadAllText(extra)=="keep");
        Require(Str(Install(),"doubao_skill")=="matched" && File.Exists(file));
        Require(Flag(manager.Uninstall(new Obj()),"ok") && !File.Exists(file) && File.ReadAllText(extra)=="keep");
        File.WriteAllText(file,PreviousGuide()+"user edit");
        Require(Str(Install(),"doubao_skill")=="conflict" && File.ReadAllText(file).EndsWith("user edit"));
        Require(Flag(manager.Uninstall(new Obj()),"ok") && File.ReadAllText(file).EndsWith("user edit"));

        // Fail the version switch after updating two guides. Both originals
        // and the prior installation must be byte-identical after recovery.
        File.WriteAllText(file,PreviousGuide());
        Require(Flag(Install(),"ok"));
        var other=manager.Install(new Obj { ["host"]="workbuddy" },source,"0.3.0-preview.5");
        var second=Path.Combine(Str(other,"host_link"),"SKILL.md");
        var current=File.ReadAllBytes(second);
        var unix=Encoding.UTF8.GetBytes(PreviousGuide());
        File.WriteAllBytes(file,original);
        File.WriteAllBytes(second,unix);
        string update=Path.Combine(home,"new.exe"), pointer=Path.Combine(home,"program","current.json");
        File.WriteAllText(update,"new fixture");
        byte[] before=File.ReadAllBytes(pointer);
        Obj Upgrade()=>manager.Install(new Obj { ["upgrade"]=true },update,"0.3.0-preview.10");
        FailNextCommit=true;
        Reject<IOException>(()=>Upgrade());
        Require(!FailNextCommit && before.SequenceEqual(File.ReadAllBytes(pointer)));
        Require(original.SequenceEqual(File.ReadAllBytes(file)) && unix.SequenceEqual(File.ReadAllBytes(second)));
        Require(Int(Upgrade()["skills"],"updated")==2);
        Require(current.SequenceEqual(File.ReadAllBytes(file)) && current.SequenceEqual(File.ReadAllBytes(second)));
        var onNew=File.ReadAllBytes(pointer);
        FailNextCommit=true;
        Reject<IOException>(()=>manager.Update(new Obj { ["rollback"]=true }));
        Require(!FailNextCommit && onNew.SequenceEqual(File.ReadAllBytes(pointer)));
        Require(current.SequenceEqual(File.ReadAllBytes(file)) && current.SequenceEqual(File.ReadAllBytes(second)));
        Require(!Directory.EnumerateFiles(home,"*.bak",SearchOption.AllDirectories).Any());

        // Editing a checkpoint cannot authorize writing arbitrary guide bytes.
        var tampered=ReadObject(pointer,0)!;
        var payloads=tampered["previous"]!["guide_restore"]!["files"]!.AsObject();
        foreach (string key in payloads.Select(pair=>pair.Key).ToArray())
            payloads[key]=Convert.ToBase64String("untrusted"u8);
        Atomic(pointer,tampered);
        var restored=manager.Update(new Obj { ["rollback"]=true });
        Require(Int(restored["skills"],"preserved")==2);
        Require(current.SequenceEqual(File.ReadAllBytes(file)) && current.SequenceEqual(File.ReadAllBytes(second)));
        Require(File.ReadAllText(extra)=="keep");
    }

    [STAThread]
    public static int Main(string[] args)
    {
        var stage=Directory.CreateTempSubdirectory("AA# 安装验证 ");
        try
        {
            string home=stage.FullName;
            if (args is ["--official-maa",var zip]) { CheckOfficialArchive(home,zip); return 0; }
            if (args is ["--resume-official-maa",var sample]) { CheckOfficialArchive(home,sample,true); return 0; }
            if (args.Length!=0) return 2;
            CheckMaaTransfers(home);
            string root=Path.Combine(home,"user","AASharp");
            string state=Path.Combine(home,"appdata","AASharp","state");
            Directory.CreateDirectory(state);
            File.WriteAllText(Path.Combine(state,"setup-v1.json"),"old binding");
            var manager=new NativeInstall(root,home,stateDirectory:state);
            var host=new Obj { ["host"]="workbuddy" };
            string source=Path.Combine(home,"AASharp-Setup.exe");
            File.WriteAllText(source,"mock a");
            CheckWindows(home,source);
            CheckDoubaoIntegration(home,source);
            string link=Path.Combine(home,"AA#.lnk");
            NativeInstall.CreateShortcut(link,source);
            Require(new FileInfo(link).Length>80);
            var first=manager.Install(host,source,"0.3.0-preview.1");
            Require(Flag(first,"ok") && Str(first,"host_state")=="matched");
            string installed=Str(first,"path");
            Require(BinaryHash(installed)==BinaryHash(source));
            Require(Flag(manager.Install(host,source,"0.3.0-preview.1"),"ok"));
            foreach (var name in new[] { "codex","doubao" })
                Require(Flag(manager.Install(new Obj{["host"]=name},source,"0.3.0-preview.1"),"ok"));
            Require(Str(manager.Update(new Obj()),"code")=="UPDATE_KEY_UNAVAILABLE");
            Reject<InvalidOperationException>(()=>manager.Install(new Obj{["host"]=home},source,"test"));
            var skill=Path.Combine(Str(first,"host_link"),"SKILL.md");
            CheckBundledGuide(skill);
            File.AppendAllText(skill,"local edit");
            Require(Str(manager.Install(host,source,"0.3.0-preview.1"),"code")=="HOST_CONFLICT");
            Require(File.ReadAllText(skill).EndsWith("local edit"));
            string pointer=Path.Combine(root,"current.json");
            Obj original=ReadObject(pointer,0)!;
            File.WriteAllText(source,"mock b");
            Require(Str(manager.Install(new Obj(),source,"0.3.1"),"code")=="VERSION_CONFLICT");
            var newer=manager.Stage(source,BinaryHash(source),"0.3.1",2);
            Busy=true;
            Require(Str(manager.Activate(original,newer,false),"code")=="BUSY");
            Busy=false;
            Require(Str(manager.Activate(original,newer,false),"state")=="updated");
            Require(Str(manager.Activate(original,newer,false),"code")=="TARGET_CHANGED");
            Require(Str(manager.Update(new Obj { ["rollback"]=true }),"state")=="rolled_back");
            Require(Str(manager.Inspect(new Obj()),"path")==installed);
            File.AppendAllText(installed,"changed");
            Reject<InvalidOperationException>(()=>manager.Inspect(new Obj()));
            Reject<InvalidOperationException>(()=>manager.Install(new Obj(),source,"test"));
            Require(File.ReadAllText(installed).EndsWith("changed"));
            File.WriteAllText(installed,"mock a");
            string unrelated=Path.Combine(root,"my-notes.txt");
            File.WriteAllText(unrelated,"keep");
            Busy=true;
            Require(Str(manager.Uninstall(new Obj()),"code")=="BUSY");
            Busy=false;
            string partial;
            using (var file=MaaCache.Acquire(root,MaaAsset(WindowsArch)))
            {
                Require(file!=null);
                partial=file.Name;
                file.WriteByte(1);
            }
            using (var claim=ClaimPrivateMaa(root))
                Require(claim!=null && Str(manager.Uninstall(new Obj()),"code")=="MAA_INSTALL_BUSY");
            Require(File.Exists(partial));
            Require(Str(manager.Uninstall(new Obj()),"state")=="uninstalled");
            Require(!File.Exists(partial) && !Directory.EnumerateFiles(root,".maa-*").Any());
            Require(!File.Exists(installed) && !File.Exists(pointer) && File.Exists(unrelated) && File.Exists(skill));
            var savedState=Directory.EnumerateDirectories(Path.Combine(root,"backups"),"state-*").Single();
            Require(!Directory.Exists(state) && File.ReadAllText(Path.Combine(savedState,"setup-v1.json"))=="old binding");
            Require(!File.Exists(Path.Combine(home,"Doubao","skills","maa-arknights-assistant","SKILL.md")));
            Require(Str(manager.Uninstall(new Obj()),"code")=="NOT_INSTALLED");
            CheckManifest();
            CheckArchive(home);
            CheckPrivateMaa(home);
            string app=Path.Combine(home,"test # 用户","AASharp","MAA");
            foreach (string name in RequiredMaaFiles)
            {
                string path=Path.Combine(app,name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path,name==RuntimeFile ? """{"runtimeOptions":{"configProperties":{"STARTUP_HOOKS":"libloader"}}}""" : name);
            }
            RecordPrivateMaa(app,app,RequiredMaaFiles);
            CheckStartup(app);
            Require(RemovePrivateMaa(Path.GetDirectoryName(app)!) && !Directory.Exists(app));
            Console.WriteLine("Native setup, private MAA isolation and recovery, legacy migration, private registry, PATH, local upgrade, abort recovery, uninstall, update/rollback and signature tests passed.");
            return 0;
        }
        finally { stage.Delete(true); }
    }
}
