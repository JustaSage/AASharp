// SPDX-License-Identifier: CC0-1.0
using System.Security.Cryptography;

namespace AASharp;

internal static partial class Cli
{
    // This list and all payloads are compiled into the CLI only. No source
    // directories, devices, saved accounts or network resources are queried.
    static readonly (string File,string Description)[] Examples = [
        ("cli/AccountsNames.cs","Validate and distinguish masked account names"),
        ("cli/QueueReview.cs","Review conflicts, limits and resource permissions"),
        ("cli/DailyTimeline.cs","Forecast daily schedules across midnight and clock changes"),
        ("cli/RunProgress.cs","Check which batch operations finished"),
        ("cli/ToolArguments.cs","Find invalid JSON arguments without echoing input"),
        ("cli/BatchSequence.cs","Reassemble the completed prefix of a batch across continuations"),
        ("cli/RunTimeline.cs","Date ordered receipts across midnight and clock changes"),
        ("cli/ReceiptBook.cs","Merge batches and count confirmed receipts by local day"),
        ("cli/ServiceDay.cs","Find the last and next daily reset at a fixed UTC offset"),
        ("cli/SelectionOrder.cs","Build an ordered selection from numbered checkboxes"),
        ("cli/LatestSnapshot.cs","Refresh a view without publishing stale results"),
        ("cli/VerifiedTransfer.cs","Resume HTTPS downloads and verify the entire file"),
        ("cli/McpProgress.cs","Send bounded MCP progress updates during one request"),
        ("cli/JsonLineRpc.cs","Check JSON-RPC requests and replies over two UTF-8 streams"),
        ("cli/SourceZip.cs","Package UTF-8 sources and compare archives without extracting them"),
        ("cli/ReviewWindow.cs","Expire and consume reviewed requests across clients"),
        ("bridge/windows/RemainingReview.cs","Confirm a reviewed batch only once"),
        ("bridge/windows/KeyReservation.cs","Temporarily reserve missing keys without releasing another caller's work"),
        ("bridge/windows/ResourceWatch.cs","Wait for an idle window to update resources"),
        ("bridge/windows/WindowLabels.cs","Format desktop and tray labels")
    ];

    static byte[] ExampleArchive()
    {
        var entries=new SortedSet<string>(StringComparer.Ordinal) {
            "LICENSE","LICENSES/CC0-1.0.txt","LICENSES/AGPL-3.0-only.txt","REUSE.toml"
        };
        foreach (string name in new[]{"Program.cs","Standalone.csproj","README.md"})
            entries.Add("tests/standalone/"+name);
        foreach ((string file,_) in Examples)
            entries.Add("maa-arknights-assistant/"+file);

        var files=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach (string path in entries)
        {
            using var source=Resource("examples/"+path);
            using var file=new MemoryStream();
            source.CopyTo(file);
            files.Add(path,file.ToArray());
        }
        return SourceZip.Create(files);
    }

    static Obj ExampleCommand(string[] args)
    {
        var result=new Obj { ["ok"]=true,["license"]="CC0-1.0",["version"]=BuildVersion,["count"]=Examples.Length };
        if (args is [] or ["--help"])
        {
            result["modules"]=new Arr(Examples.Select(entry=>(JsonNode?)new Obj {
                ["path"]="maa-arknights-assistant/"+entry.File,["description"]=entry.Description
            }).ToArray());
            result["message"]=$"{Examples.Length} reusable C# examples (CC0-1.0)\n"+
                string.Join("\n",Examples.Select(x=>"  "+Path.GetFileName(x.File).PadRight(22)+x.Description))+
                "\n\nSave locally with aa# examples --export [file.zip]. No extra tools needed to export."+
                "\nCompare with this build using aa# examples --verify file.zip.";
            return result;
        }
        bool verify=args is ["--verify",_];
        if (!verify && args is not (["--export"] or ["--export",_]))
            return Problem("INVALID_ARGUMENT","Use aa# examples --export [file.zip] or aa# examples --verify file.zip.","examples");
        string revision=BuildVersion.Split('+').Last();
        string suffix=Regex.IsMatch(revision,@"\A[0-9a-f]{40}\z") ? "-"+revision[..7] : "";
        string target=args.Length==2 ? args[1] : "AA-CC0-sample"+suffix+".zip";
        string? temp=null;
        try
        {
            string path=Path.GetFullPath(target);
            string? parent=Path.GetDirectoryName(path);
            if (!path.EndsWith(".zip",StringComparison.OrdinalIgnoreCase) || Path.GetFileName(path).Length<=4 ||
                !IsRegularLocal(path) || parent==null || !Directory.Exists(parent))
                return Problem("INVALID_ARGUMENT","Choose a .zip file in an existing local folder.","examples");
            if (verify)
            {
                byte[] expected=ExampleArchive();
                using var candidate=File.OpenRead(path);
                if (!SourceZip.Matches(candidate,expected))
                    return Problem("EXAMPLES_DIFFER","This ZIP differs from the examples in this build. Check the version. Nothing was extracted.","examples","check_version");
                result["code"]="EXAMPLES_VERIFIED";
                result["sha256"]=Convert.ToHexStringLower(SHA256.HashData(expected));
                result["message"]=$"Exact match for all {Examples.Length} CC0 examples in this build. Nothing was extracted.";
                return result;
            }
            if (File.Exists(path) || Directory.Exists(path))
                return Problem("FILE_EXISTS","That file already exists. Choose another name.","examples");
            byte[] content=ExampleArchive();
            string stage=Path.Combine(parent,".aa-examples-"+Guid.NewGuid().ToString("N")+".tmp");
            using (var file=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                temp=stage;
                file.Write(content);
            }
            File.Move(stage,path,overwrite:false);
            temp=null;
            result["path"]=path;
            result["sha256"]=Convert.ToHexStringLower(SHA256.HashData(content));
            result["message"]=$"Saved {Examples.Length} CC0 examples to {path}\n"+
                "To run them with .NET 10, unzip the file and run dotnet run --project tests/standalone.";
            return result;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            if (verify) return Problem("EXAMPLES_UNREADABLE","Could not read the ZIP. Check the file and permissions.","examples");
            return Problem("EXPORT_FAILED","Could not save the ZIP. Check the local folder, filename and permissions.","examples");
        }
        finally
        {
            if (temp!=null)
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
