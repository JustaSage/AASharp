// SPDX-License-Identifier: CC0-1.0
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    sealed partial class NativeInstall
    {
        readonly record struct UserPath(string? Text, RegistryValueKind Kind);
        readonly record struct PathEdit(UserPath Before, UserPath After);

        [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
        static extern nint SendMessageTimeoutW(nint window, uint message, nuint parameter,
            string data, uint flags, uint milliseconds, out nuint result);

        void NotifyPath()
        {
            if (notifyEnvironment)
                SendMessageTimeoutW(0xffff,0x1a,0,"Environment",2,250,out _);
        }

        static UserPath ReadPath(RegistryKey? key)
        {
            var raw=key?.GetValue("Path",null,RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is string value) return new(value,key!.GetValueKind("Path"));
            return key==null || !key.GetValueNames().Contains("Path",StringComparer.OrdinalIgnoreCase)
                ? new(null,RegistryValueKind.None) : new(null,RegistryValueKind.Unknown);
        }

        bool WritePath(UserPath expected,UserPath target)
        {
            using var env=hive!.CreateSubKey("Environment");
            if (ReadPath(env)!=expected) return false;
            if (target.Text==null) env.DeleteValue("Path",false);
            else env.SetValue("Path",target.Text,target.Kind);
            return true;
        }

        static bool HasCommand(string raw,string folder)
        {
            // Compare expanded names only for collision detection. Never write them back.
            var value=Environment.ExpandEnvironmentVariables(raw.Trim().Trim('"'));
            if (value.Length==0) return false;
            if (value.Contains(';')) return value.Split(';').Any(entry=>HasLocalCommand(entry,folder));
            return HasLocalCommand(value,folder);
        }

        static bool HasLocalCommand(string value,string folder)
        {
            if (!Path.IsPathFullyQualified(value) || value.StartsWith(@"\\",StringComparison.Ordinal)) return false;
            if (SamePath(Path.TrimEndingDirectorySeparator(value),folder)) return true;
            foreach (string ext in new[]{"",".exe",".com",".cmd",".bat",".ps1",".vbs",".js",".wsf"})
                if (File.Exists(Path.Combine(value,"aa#"+ext))) return true;
            return false;
        }

        // Only an explicit desktop-install choice can acquire ownership. Updates can
        // replace an exact, unique entry in place. Ambiguous or edited entries are left alone.
        PathEdit? PlanPath(Obj? prior,Obj? next,bool requested=false)
        {
            bool owned=Flag(prior,"terminal_owned");
            if (next!=null)
            {
                next.Remove("terminal_owned");
                next.Remove("terminal_created");
                next.Remove("terminal_path");
                next["terminal_state"]="not_requested";
            }
            if (!owned && !requested) return null;
            PathEdit? Skip(string state)
            {
                if (next!=null) next["terminal_state"]=state;
                return null;
            }
            using var env=hive!.OpenSubKey("Environment");
            var before=ReadPath(env);
            if (before.Kind is not (RegistryValueKind.None or RegistryValueKind.String or RegistryValueKind.ExpandString))
                return Skip("unavailable");
            var entries=string.IsNullOrEmpty(before.Text) ? new List<string>() : before.Text.Split(';').ToList();
            int index=-1;
            if (owned)
            {
                string old=Path.GetDirectoryName(Str(prior,"path"))!;
                index=entries.IndexOf(old);
                if (index<0 || entries.LastIndexOf(old)!=index) return Skip("changed");
            }
            bool created=owned ? Flag(prior,"terminal_created") : before.Text==null;
            PathEdit RemoveOwned()
            {
                entries.RemoveAt(index);
                return new(before,created && entries.Count==0
                    ? new UserPath(null,RegistryValueKind.None) : new UserPath(string.Join(';',entries),before.Kind));
            }
            if (next==null) return RemoveOwned();
            string folder=Path.GetDirectoryName(Str(next,"path"))!;
            if (folder.Contains(';') || folder.Contains('%')) return Skip("unavailable");
            if (!owned || entries[index]!=folder)
            {
                var system=notifyEnvironment ? Environment.GetEnvironmentVariable("Path",EnvironmentVariableTarget.Machine) : null;
                if (entries.Where((_,i)=>i!=index).Concat(system?.Split(';') ?? []).Any(raw=>HasCommand(raw,folder)))
                {
                    next["terminal_state"]="conflict";
                    return owned ? RemoveOwned() : null;
                }
            }
            if (!owned) entries.Add(folder);
            else entries[index]=folder;
            string value=string.Join(';',entries);
            if (value.Length>=32767) return Skip("unavailable");
            next["terminal_owned"]=true;
            next["terminal_created"]=created;
            next["terminal_path"]=folder;
            next["terminal_state"]="registered";
            if (value==before.Text) return null;
            return new(before,new UserPath(value,before.Kind==RegistryValueKind.None ? RegistryValueKind.ExpandString : before.Kind));
        }
    }
}
