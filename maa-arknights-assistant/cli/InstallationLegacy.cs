// SPDX-License-Identifier: CC0-1.0
namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        string LegacyCommand => Path.Combine(home,".local","bin","aa#.exe");
        string LegacyRecord => Path.Combine(home,".maa-skill","managed","cli.json");

        // Only adopt the former managed AA# entry, never an arbitrary command on PATH.
        string PreviousCommandHash()
        {
            Require(IsRegularLocal(LegacyCommand) && IsRegularLocal(LegacyRecord) &&
                File.Exists(LegacyCommand) && File.Exists(LegacyRecord),"找不到已托管的旧命令，未迁移");
            var row=ReadObject(LegacyRecord,32768);
            Require(row!=null && Str(row,"state")=="installed" && Str(row,"runtime")=="dotnet-single-file" &&
                SamePath(Str(row,"path"),LegacyCommand) && new FileInfo(LegacyCommand).Length<=MaxBinary &&
                BinaryHash(LegacyCommand)==Str(row,"sha256"),"旧命令与安装记录不符，已保留原文件");
            return Str(row,"sha256");
        }

        string? ReplaceLegacy(Obj record,Obj? prior,bool migrate)
        {
            bool owned=Flag(prior,"legacy_command");
            record.Remove("legacy_command");
            if (!owned && !migrate) return null;
            string previous=owned ? Str(prior,"sha256") : PreviousCommandHash();
            Require(IsRegularLocal(LegacyCommand) && File.Exists(LegacyCommand) &&
                BinaryHash(LegacyCommand)==previous,"旧命令已被修改，未覆盖");
            record["legacy_command"]=true;
            if (Str(record,"sha256")==previous) return null;
            string folder=Path.Combine(home,".maa-skill","backups","command-"+Guid.NewGuid().ToString("N"));
            string backup=Path.Combine(folder,"aa#.exe");
            Require(IsRegularLocal(backup),"备份位置无效");
            Directory.CreateDirectory(folder);
            if (!owned) File.Copy(LegacyRecord,Path.Combine(folder,"cli.json"));
            string stage=LegacyCommand+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.Copy(Str(record,"path"),stage);
                Require(BinaryHash(stage)==Str(record,"sha256") && BinaryHash(LegacyCommand)==previous,
                    "切换期间命令发生变化，已停止");
                File.Replace(stage,LegacyCommand,backup);
                return backup;
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }
    }
}
