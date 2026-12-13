// SPDX-License-Identifier: CC0-1.0
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileHandleInfo
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileHandleInfo info);

    static Obj UninstallAssistant(Obj p) => Distribution.Uninstall(p);
    static int FinishUninstall(string token) => Distribution.Finish(token);

    sealed partial class NativeInstall
    {
        const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\JustaSage.AASharp";
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        string Shortcut => Path.Combine(startMenu!, "AA#.lnk");
        static string Tray(Obj row) => $"\"{Str(row,"path")}\" desktop --tray";

        // IShellLinkW is implemented by Windows Shell, without a script interpreter.
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class ShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ILink
        {
            void GetPath(); void GetIDList(); void SetIDList(); void GetDescription();
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
            void GetWorkingDirectory(); void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string folder);
            void GetArguments(); void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string value);
            void GetHotkey(); void SetHotkey(); void GetShowCmd(); void SetShowCmd();
            void GetIconLocation(); void SetIconLocation(); void SetRelativePath(); void Resolve();
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
        }

        internal static void CreateShortcut(string filename,string exe,string arguments="")
        {
            var link = new ShellLink();
            try
            {
                var api = (ILink)link;
                api.SetPath(exe);
                api.SetArguments(arguments);
                api.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
                api.SetDescription("AA#");
                ((IPersistFile)link).Save(filename,true);
            }
            finally { Marshal.FinalReleaseComObject(link); }
        }

        Dictionary<string,object> AppValues(Obj record)
        {
            string exe = Str(record,"path");
            return new()
            {
                ["DisplayName"]="AA#", ["Publisher"]="JustaSage",
                ["DisplayVersion"]=Str(record,"version").Split('+')[0],
                ["InstallLocation"]=root, ["DisplayIcon"]=$"\"{exe}\",0",
                ["UninstallString"]=$"\"{exe}\" uninstall", ["QuietUninstallString"]=$"\"{exe}\" uninstall --quiet",
                ["NoModify"]=1, ["NoRepair"]=1, ["URLInfoAbout"]="https://aasharp.io/"
            };
        }

        static bool OwnedEntry(RegistryKey key, Dictionary<string,object> expected) =>
            key.SubKeyCount == 0 && expected.All(kv => Equals(key.GetValue(kv.Key,null,
                RegistryValueOptions.DoNotExpandEnvironmentNames),kv.Value));

        void WriteRegistration(Obj record)
        {
            using var key = hive!.CreateSubKey(UninstallKey);
            foreach (var pair in AppValues(record)) key.SetValue(pair.Key,pair.Value);
            key.Flush();
            Require(OwnedEntry(key,AppValues(record)), "Windows 应用登记回读不一致");
        }

        void RemoveRegistration(Obj record)
        {
            using (var key = hive!.OpenSubKey(UninstallKey,true))
            {
                if (key == null) return;
                var values = AppValues(record);
                Require(OwnedEntry(key,values),"卸载登记已变化，保留原记录");
                foreach (var pair in values) key.DeleteValue(pair.Key,false);
                if (key.ValueCount != 0 || key.SubKeyCount != 0) return;
            }
            hive.DeleteSubKey(UninstallKey,false);
        }

        void SwitchRun(Obj previous, Obj? next)
        {
            using var key = hive!.OpenSubKey(RunKey,true);
            if (key?.GetValue("AASharp",null,RegistryValueOptions.DoNotExpandEnvironmentNames) is not string old ||
                old != Tray(previous)) return;
            if (next != null) key.SetValue("AASharp",Tray(next));
            else key.DeleteValue("AASharp",false);
        }

        // Publish the pointer last. Never take possession of an unrelated shortcut or registry key.
        void Publish(Obj record, Obj? prior, bool terminal=false, bool migrate=false)
        {
            record["hosts"] ??= prior?["hosts"]?.DeepClone() ?? new Arr();
            record["versions"] ??= prior?["versions"]?.DeepClone() ?? new Arr();
            var versions = record["versions"]!.AsArray();
            var hash = Str(record,"sha256");
            if (!versions.Any(v => v!.GetValue<string>() == hash)) versions.Add(hash);
            Require(Encoding.UTF8.GetByteCount(record.ToJsonString()) <= 120 * 1024, "安装记录已达到上限");
            using var runtime=PrepareRuntime(record,prior);
            if (hive == null)
            {
                Atomic(Pointer,record);
                CommitRuntime(runtime,record,prior);
                return;
            }
            var pathEdit=PlanPath(prior,record,terminal);
            var link = Shortcut;
            Require(IsRegularLocal(link),"开始菜单目录包含链接，未修改");
            bool hasEntry;
            using (var key = hive.OpenSubKey(UninstallKey))
            {
                hasEntry = key != null;
                Require(key == null || (prior != null && OwnedEntry(key,AppValues(prior))),"已存在其他 Windows 应用登记，未覆盖");
            }
            bool hasLink=File.Exists(link);
            if (hasLink)
                Require(prior != null && BinaryHash(link)==Str(prior,"shortcut_sha256"),"开始菜单已存在其他 AA# 快捷方式，未覆盖");
            bool changed = prior == null || hash != Str(prior,"sha256");
            string folder = Path.GetDirectoryName(link)!;
            Directory.CreateDirectory(folder);
            string stage = Path.Combine(folder,$".aa-{Guid.NewGuid():N}.lnk");
            string backup = stage + ".bak";
            string? legacyBackup=null;
            bool published=false,shortcutChanged=false,registryChanged=false,pathChanged=false;
            try
            {
                if (!hasLink || changed)
                {
                    CreateShortcut(stage,Str(record,"path"));
                    record["shortcut_sha256"]=BinaryHash(stage);
                    if (hasLink) File.Replace(stage,link,backup);
                    else File.Move(stage,link);
                    shortcutChanged=true;
                }
                if (!hasEntry || changed)
                {
                    registryChanged=true;
                    WriteRegistration(record);
                    if (prior != null) SwitchRun(prior,record);
                }
                if (pathEdit is { } edit)
                {
                    Require(WritePath(edit.Before,edit.After),"用户 PATH 已更改，未覆盖当前设置");
                    pathChanged=true;
                }
                legacyBackup=ReplaceLegacy(record,prior,migrate);
                if (!JsonNode.DeepEquals(record,prior)) Atomic(Pointer,record);
                CommitRuntime(runtime,record,prior);
                published=true;
                if (pathChanged) NotifyPath();
            }
            finally
            {
                if (!published)
                {
                    if (legacyBackup!=null && BinaryHash(LegacyCommand)==hash) File.Replace(legacyBackup,LegacyCommand,null);
                    if (pathChanged && pathEdit is { } edited) WritePath(edited.After,edited.Before);
                    if (shortcutChanged && File.Exists(link) && BinaryHash(link)==Str(record,"shortcut_sha256"))
                    {
                        if (hasLink) File.Replace(backup,link,null);
                        else File.Delete(link);
                    }
                    if (registryChanged)
                    {
                        if (prior != null) SwitchRun(record,prior);
                        if (hasEntry) WriteRegistration(prior!);
                        else RemoveRegistration(record);
                    }
                }
                if (File.Exists(stage)) File.Delete(stage);
                if (published && File.Exists(backup)) File.Delete(backup);
            }
        }

        static void EmptyFolder(string folder)
        {
            if (IsRegularLocal(folder) && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                Directory.Delete(folder,false);
        }

        void RemoveHost(string host)
        {
            if (!Path.IsPathFullyQualified(host) || !SamePath(Path.GetFileName(host),Skill) || CheckHost(host)!="matched") return;
            File.Delete(Path.Combine(host,"SKILL.md"));
            EmptyFolder(host);
        }
    }
}
