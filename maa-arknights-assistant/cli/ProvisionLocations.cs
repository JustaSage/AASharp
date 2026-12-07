// SPDX-License-Identifier: CC0-1.0
using Microsoft.Win32;

namespace AASharp;

internal static partial class Cli
{
    static Obj RegisteredCandidate(string exe, string state, bool registered)
    {
        if (!IsRegularLocal(exe) || !Path.GetFileName(exe).Equals("MAA.exe",StringComparison.OrdinalIgnoreCase) ||
            !CompleteMaa(Path.GetDirectoryName(exe)!))
            return InstallFailure("MAA_INCOMPLETE","发现不完整或无法核验的 MAA，请检查原安装，未覆盖文件");
        var info = FileVersionInfo.GetVersionInfo(exe);
        string version = "v" + (info.ProductVersion ?? "").Split('+')[0].TrimStart('v');
        if (info.ProductName != "MAA" || version != SupportedMaa)
            return InstallFailure("MAA_VERSION_MISMATCH",$"仅支持官方 MAA {SupportedMaa}，未修改现有安装");
        return new Obj { ["ok"]=true, ["code"]="OK", ["state"]=state, ["path"]=Path.GetFullPath(exe),
            ["version"]=version, ["registered"]=registered };
    }

    static IEnumerable<string> KnownMaaLocations()
    {
        foreach (var drive in DriveInfo.GetDrives())
            if (drive.DriveType == DriveType.Fixed)
                foreach (string name in new[] { "MAA", "MaaAssistantArknights" })
                    yield return Path.Combine(drive.Name,name,"MAA.exe");
        foreach (var special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                   Environment.SpecialFolder.LocalApplicationData })
        {
            string folder = Environment.GetFolderPath(special);
            if (!Path.IsPathFullyQualified(folder)) continue;
            foreach (string dir in new[] { "MAA", "MaaAssistantArknights", @"Programs\MAA" })
                yield return Path.Combine(folder,dir,"MAA.exe");
        }
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var key = RegistryKey.OpenBaseKey(hive,view);
            using var root = key.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root == null) continue;
            foreach (string entry in root.GetSubKeyNames())
            {
                using var program = root.OpenSubKey(entry);
                if (program?.GetValue("DisplayName") is string label &&
                    (label.Equals("MAA",StringComparison.OrdinalIgnoreCase) || label.Contains("MaaAssistantArknights",StringComparison.OrdinalIgnoreCase))
                    && program.GetValue("InstallLocation") is string dir && Path.IsPathFullyQualified(dir.Trim('"')))
                    yield return Path.Combine(dir.Trim('"'),"MAA.exe");
            }
        }
    }

    static Obj FindMaa()
    {
        string? registered;
        try { registered = AppPath(); }
        catch (InvalidOperationException)
        { return InstallFailure("MAA_REGISTRATION_INVALID","现有 MAA 登记已失效，请核对原路径。未覆盖登记"); }
        using var current = Process.GetCurrentProcess();
        var running = new List<string>();
        foreach (var p in Process.GetProcessesByName("MAA"))
        using (p)
        {
            if (p.SessionId != current.SessionId) continue;
            if (p.MainModule?.FileName is not string path)
                return InstallFailure("MAA_PROCESS_UNVERIFIED","无法核实正在运行的 MAA");
            running.Add(Path.GetFullPath(path));
        }
        if (running.Count > 1 || (running.Count == 1 && registered != null &&
                !string.Equals(running[0], registered, StringComparison.OrdinalIgnoreCase)))
            return InstallFailure("MAA_CONFLICT","多个 MAA 实例或运行中的程序与登记不一致，未选择或启动另一份");
        if (registered != null) return RegisteredCandidate(registered,"registered",true);
        if (running.Count == 1) return RegisteredCandidate(running[0],"running",false);
        if (Environment.GetEnvironmentVariable("MAA_GUI_EXE") is { Length:>0 } explicitPath)
            return RegisteredCandidate(explicitPath,"found",false);
        // PATH is not a trusted installation source. Never silently register a
        // binary supplied by a potentially unrelated command working directory.
        var candidates = KnownMaaLocations().Where(IsRegularLocal).Where(File.Exists)
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (candidates.Length > 1)
        {
            var conflict = InstallFailure("MAA_SELECTION_REQUIRED","找到多份 MAA，请确认要使用的安装");
            conflict["candidates"] = JsonSerializer.SerializeToNode(candidates);
            return conflict;
        }
        if (candidates.Length == 1) return RegisteredCandidate(candidates[0],"found",false);
        return new Obj { ["ok"]=true, ["state"]="missing", ["code"]="MAA_MISSING", ["path"]=null,
            ["registered"]=false, ["version"]=null };
    }
}
