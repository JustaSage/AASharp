// SPDX-License-Identifier: CC0-1.0
// Opt-in, read-only access to two official archives. Only the test directory
// receives files. No account, network, installer registration or process launch.
using System.IO.Compression;

namespace AASharp;

internal static partial class Cli
{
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
