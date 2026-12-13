// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        static string GuideHash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
        static string GuideKey(string host) => GuideHash(Encoding.UTF8.GetBytes(host.ToUpperInvariant()));

        static byte[]? RestoredGuide(Obj? saved,string key,byte[] current)
        {
            // A checkpoint may select only known, unmodified releases. It
            // cannot supply a path, executable or arbitrary replacement text.
            if (saved?["changes"] is not Obj changes || changes[key] is not Obj change ||
                Str(change,"installed")!=GuideHash(current) || saved["files"] is not Obj files) return null;
            string original=Str(change,"original"), encoded=Str(files,original);
            if (encoded.Length is 0 or > 21848) return null;
            byte[] data;
            try { data=Convert.FromBase64String(encoded); }
            catch (FormatException) { return null; }
            return data.Length<=16384 && GuideHash(data)==original &&
                GuideState(data) is "matched" or "official_previous" ? data : null;
        }

        sealed record GuideSwap(string FileName,string Backup,string Installed)
        {
            public void Finish(bool committed)
            {
                if (committed) File.Delete(Backup);
                else if (IsRegularLocal(FileName) && File.Exists(FileName) && BinaryHash(FileName)==Installed)
                    File.Replace(Backup,FileName,null);
            }
        }

        Obj PublishUpgrade(Obj record,Obj prior,bool rollback)
        {
            var saved=record["guide_restore"] as Obj;
            record.Remove("guide_restore");
            var hosts=OwnedList(prior,"hosts").ToHashSet(StringComparer.OrdinalIgnoreCase);
            string automatic=rollback ? "" : DesktopSkill();
            bool detected=automatic.Length!=0 && !hosts.Contains(automatic);
            if (detected && CheckHost(automatic)=="official_previous") hosts.Add(automatic);
            var changes=new Obj();
            var files=new Obj();
            var swaps=new List<GuideSwap>();
            var latest=Encoding.UTF8.GetBytes(Guide.Value);
            int preserved=0,missing=0,matched=0;
            bool committed=false;
            try
            {
                foreach (string host in hosts)
                {
                    if (!Path.IsPathFullyQualified(host) || !SamePath(Path.GetFileName(host),Skill) ||
                        !IsRegularLocal(host) || !SamePath(Path.GetFullPath(host),host))
                    {
                        preserved++;
                        continue;
                    }
                    string file=Path.Combine(host,"SKILL.md");
                    string state=CheckHost(host);
                    if (state is "missing" or "missing_guide" || (!File.Exists(file) && !Directory.Exists(file)))
                    {
                        missing++;
                        continue;
                    }
                    if (state is not ("matched" or "official_previous")) { preserved++; continue; }
                    string key=GuideKey(host);
                    if (rollback && (saved?["changes"] is not Obj priorChanges || priorChanges[key]==null)) continue;
                    if (!rollback && state=="matched") { matched++; continue; }
                    var original=File.ReadAllBytes(file);
                    if (original.Length>16384 || GuideState(original)!=state) { preserved++; continue; }
                    var next=rollback ? RestoredGuide(saved,key,original) : latest;
                    if (next==null) { preserved++; continue; }
                    string installed=GuideHash(next), digest=GuideHash(original);
                    string stage=file+"."+Guid.NewGuid().ToString("N")+".tmp", backup=stage+".bak";
                    try
                    {
                        using (var output=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            output.Write(next);
                        Require(IsRegularLocal(file) && BinaryHash(file)==digest,"技能说明已变化，未覆盖本地修改");
                        File.Replace(stage,file,backup);
                        swaps.Add(new(file,backup,installed));
                        Require(BinaryHash(backup)==digest,"技能说明已变化，保留原文件");
                    }
                    finally { if (File.Exists(stage)) File.Delete(stage); }

                    changes[key]=new Obj { ["original"]=digest, ["installed"]=installed };
                    files[digest]=Convert.ToBase64String(original);
                }
                if (changes.Count!=0)
                    record["previous"]!["guide_restore"]=new Obj { ["changes"]=changes, ["files"]=files };
                // Do not recreate a guide the user deleted from a registered host.
                if (detected)
                {
                    string integration=PublishWithGuide(record,prior);
                    if (!hosts.Contains(automatic) && integration=="conflict") preserved++;
                }
                else Publish(record,prior);
                committed=true;
                return new Obj { ["updated"]=rollback ? 0 : swaps.Count, ["restored"]=rollback ? swaps.Count : 0,
                    ["preserved"]=preserved, ["missing"]=missing, ["matched"]=matched };
            }
            finally
            {
                // A locked file must not prevent the remaining guides from
                // being restored. Preserve backups if recovery is incomplete.
                Exception? failure=null;
                foreach (var edit in swaps.AsEnumerable().Reverse())
                {
                    try { edit.Finish(committed); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failure??=ex; }
                }
                if (failure!=null && !committed) throw new IOException("未能恢复部分技能说明，已保留备份。",failure);
            }
        }
    }
}
