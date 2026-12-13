namespace AASharp;

internal static partial class Cli
{
    // A saved update name can outlive its package. Only consider a local
    // official-format file for the running version, architecture and target.
    // Presence is evidence of a pending restart, not proof of package integrity.
    static bool ProgramVersion(string value)=>Regex.IsMatch(value,@"\Av(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z");
    internal static Obj? ProgramStatus(Version running,string? target,string? package,string folder)
    {
        if (running.Build<0 || running.Revision>0 || package==null) return null;
        string current="v"+running.ToString(3);
        if (!ProgramVersion(current)) return null;
        var result=new Obj { ["running_version"]=current, ["state"]=package=="" ? "no_package" : "unverified" };
        if (package=="" || target==null || !ProgramVersion(target) ||
            Version.Parse(target[1..])<=Version.Parse(current[1..]) || WindowsArch=="") return result;
        foreach (string name in new[]{ $"MAAComponent-OTA-{current}_{target}-win-{WindowsArch}.zip",
            $"MAA-{target}-win-{WindowsArch}.zip" })
        {
            string local=Path.Combine(folder,name);
            if (!string.Equals(package,name,StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(package,local,StringComparison.OrdinalIgnoreCase)) continue;
            if (!IsRegularLocal(local) || !File.Exists(local) || new FileInfo(local).Length==0) return result;
            return PendingProgram(current,target);
        }
        return result;
    }

    static Obj PendingProgram(string running,string target)=>new() {
        ["running_version"]=running, ["state"]="restart_pending", ["target_version"]=target,
        ["known_version"]=target==SupportedMaa
    };

    // Project only the public fields. Do not copy paths, URLs or unknown
    // strings from a GUI into a preview, receipt or MCP response.
    static Obj? ProgramReport(Obj gui)
    {
        if (gui["program_update"] is not Obj data || !ProgramVersion(Str(data,"running_version"))) return null;
        string running=Str(data,"running_version"),target=Str(data,"target_version");
        string state=Str(data,"state");
        if (state=="restart_pending" && ProgramVersion(target) && Version.Parse(target[1..])>Version.Parse(running[1..]))
            return PendingProgram(running,target);
        return new Obj { ["running_version"]=running,["state"]=state=="no_package" ? state : "unverified" };
    }

    static Obj? RotationUpdate(Obj gui,IEnumerable<string> names)
    {
        if (!names.Any(name=>name!=Str(gui,"profile"))) return null;
        var report=ProgramReport(gui);
        return Str(report,"state")=="no_package" ? null : report;
    }
    static string ProgramNotice(Obj? report,bool zh)
    {
        if (report==null || Str(report,"state")=="no_package") return "";
        if (Str(report,"state")!="restart_pending")
            return zh?"有待核对的 MAA 更新包，请查看更新设置。":"Check the pending package in MAA Update Settings.";
        string current=Str(report,"running_version"),target=Str(report,"target_version");
        string message=zh?$"当前为 MAA {current}。下次启动时将尝试更新至 {target}。":
            $"MAA {current} is running. The update to {target} is queued for the next launch.";
        if (!Flag(report,"known_version")) message+=zh?"AA# 尚未验证目标版本。":" AA# hasn't verified the new version yet.";
        return message;
    }

    static readonly Regex UpdateRecord = new(
        @"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3})\]\[(?:INF|WRN|ERR|FTL|DBG)\]\[(\w+)\] *<\d+> (.*)$");
    const string UpdateVersionPattern = @"""?v?\d+\.\d+\.\d+(?:[-+.][A-Za-z0-9.\-]+)*""?";
    static readonly Regex UpdateHttp = new(@"^HTTP: \w+ GET https://([^/:?# ]+)(/[^? #]*)(?:[? ][^\n]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Only the logger that owns the decision may set it. HTTP traffic merely
    // invalidates the previous comparison. Never persist a URL or log fragment.
    static (string Target, string State)? ClassifyUpdate(string source, string message)
    {
        bool Starts(params string[] prefixes) => prefixes.Any(p => message.StartsWith(p, StringComparison.Ordinal));
        switch (source)
        {
            case "Bootstrapper":
                if (message is "MaaAssistantArknights GUI started" or "MaaAssistantArknights GUI exited") return ("both", "unknown");
                if (message is "Pending update package detected, applying before full startup" or
                    "Pending update package handed off to external updater, exiting current process") return ("program", "in_progress");
                if (message is "Delegated pending update completed successfully" or
                    "Pending update package applied, restarting application") return ("program", "applied");
                if (Starts("Delegated pending update failed. Reason:", "Pending update package could not be delegated because",
                    "Pending update package left the installation in an incomplete state.", "Pending update package could not be applied,"))
                    return ("program", "failed");
                break;
            case "VersionUpdateDialogViewModel":
                if (Regex.IsMatch(message, "^New version found: " + UpdateVersionPattern + "$") ||
                    Starts("No OTA package found, but full package found.",
                        "MirrorChyan returned full package, OTA may be building. Will retry after 10s.",
                        "MirrorChyan OTA package ready after retry.", "MirrorChyan full package download canceled by user before download:",
                        "Full package download canceled by user before download:"))
                    return ("program", "available");
                if (Starts("Failed to check update by Maa API.", "Failed to get update info from MAA API.",
                    "Update package download finally failed", "Update package download refused for ")) return ("program", "failed");
                break;
            case "ConfigFactory":
                if (Regex.IsMatch(message, @"^Configuration Root\.Update\.Name has been set: \x60[^\x60]*\x60 -> \x60" +
                    UpdateVersionPattern + @"\x60, save scheduled$")) return ("program", "available");
                break;
            case "PendingUpdateApplier":
                if (Starts("Delegating pending update apply to external updater:") ||
                    message == "Applying pending OTA package in current process because it only touches resource files.")
                    return ("program", "in_progress");
                if (Starts("Pending update package was rejected:", "Failed to apply pending update package:",
                    "Pending update package is invalid:")) return ("program", "failed");
                break;
            case "ResourceUpdater":
                if (Regex.IsMatch(message, @"^New version found: \d{4}-\d\d-\d\d\+\d\d:\d\d:\d\d\.\d{3},")) return ("resources", "available");
                if (Starts("Failed to check resource update from GitHub", "Failed to extract MaaResourceMirrorchyan.zip:",
                    "Failed to copy folders:", "Failed to import local resource package:", "Failed to extract resource package ",
                    "Failed to merge resource package ", "Failed to reload resource after import", "Failed to send GET request to "))
                    return ("resources", "failed");
                if (message == "Resource is already reloading, skip this request.") return ("resources", "in_progress");
                break;
            case "HttpResponseLoggingExtension":
                var match = UpdateHttp.Match(message);
                if (!match.Success) break;
                var host = match.Groups[1].Value.ToLowerInvariant();
                var route = match.Groups[2].Value.ToLowerInvariant();
                if (host is "mirrorchyan.com" or "api.mirrorchyan.com")
                {
                    if (route == "/api/resources/maaresource/latest") return ("resources", "unknown");
                    if (route == "/api/resources/maa/latest") return ("program", "unknown");
                }
                if (host == "api.maa.plus" && route == "/maaassistantarknights/api/version/summary.json") return ("program", "unknown");
                if (host == "api.github.com")
                {
                    if (route == "/repos/maaassistantarknights/maaresource/contents/resource/version.json") return ("resources", "unknown");
                    if (route.StartsWith("/repos/maaassistantarknights/maarelease/contents/maaassistantarknights/api/version/",
                        StringComparison.Ordinal)) return ("program", "unknown");
                }
                break;
        }
        return null;
    }

    static bool ValidUpdateState(Obj? state)
    {
        if (state?.Count != 2) return false;
        foreach (var key in new[] { "program", "resources" })
        {
            if (state[key] is not Obj record || record.Count != 2 ||
                Str(record, "state") is not ("unknown" or "available" or "in_progress" or "failed" or "applied") ||
                Num(record, "observed", -1) is < 0 or >= 1e11) return false;
        }
        return true;
    }

    static Obj UpdateScan(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return new();
        string cache = Path.Combine(Dir, "updates-wpf-v1-" + DiagnosticHash(path.ToLowerInvariant())[..24] + ".json");
        var prior = ReadDiagnosticJson(cache, 2048);
        using var stream = OpenDiagnosticLog(path);
        long size = stream.Length, stamp = file.LastWriteTimeUtc.Ticks;
        string id = LogFileId(stream);
        Obj Decision(string state, double observed) => new() { ["state"] = state, ["observed"] = observed };
        var state = new Obj { ["program"] = Decision("unknown", 0), ["resources"] = Decision("unknown", 0) };
        long start = Math.Max(0, size - DiagnosticTailLimit);
        bool dropFirst = start > 0;
        if (Str(prior, "identity") == id && prior["state"] is Obj saved && ValidUpdateState(saved)
            && prior["end"] is JsonValue index && index.TryGetValue<long>(out long end) && end >= 0
            && prior["size"] is JsonValue count && count.TryGetValue<long>(out long oldSize) && oldSize >= end && size >= oldSize
            && Str(prior, "anchor") == LogAnchor(stream, end))
        {
            if (size == oldSize && prior["stamp"] is JsonValue time && time.TryGetValue<long>(out long oldStamp) && stamp == oldStamp)
                return saved;
            if (size > oldSize && size - end <= DiagnosticTailLimit)
            {
                start = end;
                state = (Obj)saved.DeepClone();
                dropFirst = false;
            }
        }

        stream.Position = start;
        var data = new byte[(int)(size - start)];
        stream.ReadExactly(data);
        var complete = Array.LastIndexOf(data, (byte)'\n') + 1;
        int pos = dropFirst ? Array.IndexOf(data, (byte)'\n') + 1 : 0;
        while (pos < complete)
        {
            int boundary = Array.IndexOf(data, (byte)'\n', pos);
            int length = boundary - pos;
            pos = boundary + 1;
            if (length > 8192) continue;
            var match = UpdateRecord.Match(Encoding.UTF8.GetString(data, boundary - length, length).TrimStart('\uFEFF').TrimEnd('\r'));
            if (!match.Success || ClassifyUpdate(match.Groups[2].Value, match.Groups[3].Value) is not { } decision ||
                !DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out var date)) continue;
            double observed = (date.ToUniversalTime() - DateTime.UnixEpoch).TotalSeconds;
            if (decision.Target is "program" or "both") state["program"] = Decision(decision.State, observed);
            if (decision.Target is "resources" or "both") state["resources"] = Decision(decision.State, observed);
        }
        try
        {
            Atomic(cache, new Obj {
                ["identity"] = id, ["size"] = size, ["stamp"] = stamp, ["end"] = start + complete,
                ["anchor"] = LogAnchor(stream, start + complete), ["state"] = state
            });
        }
        catch (Exception e) when (DiagnosticReadError(e)) { }
        return state;
    }

    static Obj CheckUpdates(Obj gui)
    {
        var result = new Obj { ["program"] = "unknown", ["resources"] = "unknown" };
        try
        {
            Obj state = DiagnosticFolder(gui) is string folder ? UpdateScan(Path.Combine(folder, "gui.log")) : new();
            double now = Now();
            foreach (var key in new[] { "program", "resources" })
            {
                string status = Str(state[key], "state", "unknown");
                double age = now - Num(state[key], "observed");
                bool active = status == "in_progress";
                if (age >= -5 && age <= (active ? 600 : 86400) && (!active || Int(gui, "pid") > 0)) result[key] = status;
            }
        }
        catch (Exception e) when (DiagnosticReadError(e)) { }
        // Prefer the live host's acknowledgement to an earlier "new version"
        // message. The GUI log does not reliably record a successful reload.
        if (gui["resource_update"] is Obj live)
        {
            string? state=Str(live,"state") switch
            {
                "updating" or "loading"=>"in_progress",
                "pending"=>"available", "applied"=>"applied",
                "retry" or "unverified"=>"failed", _=>null
            };
            if (state!=null) result["resources"]=state;
        }
        return result;
    }
}
