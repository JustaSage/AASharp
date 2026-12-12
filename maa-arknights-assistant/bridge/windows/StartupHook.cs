// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
// .NET startup hook for the Windows GUI. No additional MaaCore handle is created.
using System.Reflection;
using System.Security.Cryptography;

public static class StartupHook
{
    static bool profileRestart;
    internal static string? HandoffToken;
    static string? hostExe,hostHash;
    static string? managedRoot;
    static bool initialized;
    static bool explicitLaunch;
    internal static bool Managed => managedRoot!=null;
    internal static bool ControlDisabled;
    static string? Consume(string name)
    {
        var value=Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name,null);
        return value;
    }
    public static void Initialize()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != "MAA" || initialized) return;
        initialized=true;
        explicitLaunch=Environment.GetEnvironmentVariable("MAA_GUI_BRIDGE")=="1";
        if (!explicitLaunch)
        {
            // In the installed runtime configuration MAA's libloader has
            // already run. Bind before the application starts loading views.
            // Environment-based launches still defer to WaitForGui below.
            try { PrepareInstalledHost(); }
            catch (Exception) { /* If dependencies are not ready, retry after WPF initialization. */ }
            _=WaitForGui();
            return;
        }
        Environment.SetEnvironmentVariable("MAA_GUI_BRIDGE", null);
        profileRestart = Environment.GetEnvironmentVariable("MAA_PROFILE_RESTART")=="1";
        Environment.SetEnvironmentVariable("MAA_PROFILE_RESTART",null);
        if (Consume("MAA_OLD_HOOKS") is string previous)
            Environment.SetEnvironmentVariable("DOTNET_STARTUP_HOOKS",previous);
        // The environment hook runs before MAA's bundled libloader startup hook.
        // Task is available via System.Runtime. The ThreadPool and Thread facades
        // live in externals and cannot be resolved until libloader has run.
        ControlDisabled=Consume("AASHARP_CONTROL_DISABLED")=="1";
        hostExe=Consume("AASHARP_HOST_EXE");
        hostHash=Consume("AASHARP_HOST_SHA256");
        HandoffToken=Consume("AASHARP_PROFILE_HANDOFF");
        _ = WaitForGui();
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void PrepareInstalledHost()
    {
        if (AASharp.Cli.ManagedLaunch() is not { } launch) return;
        (managedRoot,hostExe,hostHash)=launch;
        profileRestart=true;
        AASharp.Cli.BindStartupUpdates();
    }

    static bool mailboxAccepted;
    static async Task WaitForGui()
    {
        try {
            for (int i=0;i<1200;i++) {
                await Task.Delay(150).ConfigureAwait(false);
                // WPF can be mapped before libloader installs its resolver.
                // Wait for the application itself before binding Serve's dependencies.
                foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) {
                    if (a.GetName().Name!="PresentationFramework") continue;
                    if (a.GetType("System.Windows.Application")?.GetProperty("Current")?.GetValue(null)==null) break;
                    if (!Managed && AASharp.Cli.ManagedLaunch() is { } launch)
                    {
                        (managedRoot,hostExe,hostHash)=launch;
                        if (!explicitLaunch) profileRestart=true; // allow a closing predecessor to release its lock
                    }
                    else if (!Managed && !explicitLaunch) return;
                    await Serve();
                    return;
                }
            }
            throw new TimeoutException("MAA GUI startup timed out");
        }
        catch (Exception e) {
            if (!mailboxAccepted && (!explicitLaunch || hostExe!=null || hostHash!=null)) return;
            try {
                Directory.CreateDirectory(Root);
                var error=e.GetBaseException();
                var detail=error is FileNotFoundException missing ? missing.FileName : error.Message;
                File.WriteAllText(Path.Combine(Root,"bridge-error.txt"),error.GetType().Name+": "+detail);
            }
            catch (Exception) { /* Never take down the GUI on a bridge error. */ }
        }
    }

    static string Root => managedRoot ?? Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".maa-gui-bridge");
    static double Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    // MAA launches its replacement at the end of Bootstrapper.OnExit, before
    // the original process releases the exclusive bridge mailbox.
    static async Task<FileStream> OpenMailbox(string path,bool handoff)
    {
        for (int n=0;;n++) {
            try { return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
            catch (IOException) when (handoff && n<100) { await Task.Delay(100).ConfigureAwait(false); }
        }
    }

    static async Task Serve()
    {
        bool hosted=hostExe!=null || hostHash!=null;
        if (hosted && (hostExe==null || hostHash==null)) return;
        if (!AASharp.Cli.AcceptMailbox(Root,hosted)) return;
        mailboxAccepted=true;
        if (Managed && !AASharp.Cli.StartupBound) _=OnUi(AASharp.Cli.BindStartupUpdates);
        Directory.CreateDirectory(Root);
        using var mutex = await OpenMailbox(Path.Combine(Root, "windows.lock"),profileRestart);
        _ = AttachLabelsWhenReady();
        if (hostExe!=null && hostHash!=null)
            _ = Task.Run(() => AASharp.Cli.RunMaaHost(hostExe,hostHash,Interlocked.Exchange(ref HandoffToken,null)));
        while (true)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(Root, "request-*.json"))
                {
                    string id = Path.GetFileNameWithoutExtension(file)[8..];
                    if (!Regex.IsMatch(id, "^[0-9a-f]{32}$")) continue;
                    string claimed = file + ".claimed";
                    try { File.Move(file, claimed); } catch (IOException) { continue; }
                    object reply;
                    Gui.CloseRequest? close = null;
                    Gui.ProfileSwitch? change = null;
                    double frameExpiry = 0;
                    double requestExpiry=0;
                    try
                    {
                        if (new FileInfo(claimed).Length > 131072) throw new Exception("Request too large");
                        var req = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(claimed));
                        if (req.GetProperty("id").GetString() != id) throw new Exception("Request id mismatch");
                        double until = req.GetProperty("expires").GetDouble();
                        requestExpiry=until;
                        if (until <= Now || until > Now + 120) throw new Exception("Expired request");
                        if (req.GetProperty("action").GetString()=="capture_frame") frameExpiry=until;
                        reply = await OnUi(() => until > Now ? Gui.Handle(req) : throw new Exception("Expired request"));
                        // The official async connection test needs a free WPF dispatcher.
                        if (reply is Task<object> pending)
                            reply = await pending.WaitAsync(TimeSpan.FromSeconds(Math.Max(0,until-Now)));
                        if (reply is Gui.ProfileSwitch switching) {
                            change=switching;
                            reply=new { ok=true,id,pid=Environment.ProcessId,state="restart_requested",profile=switching.Target };
                        } else if (reply is Gui.CloseRequest accepted) {
                            close = accepted;
                            reply = new { ok=true, id, pid=accepted.Pid, state="close_requested" };
                        }
                    }
                    catch (Exception ex) { reply = new { ok = false, error = ex.GetBaseException().Message }; }
                    finally { File.Delete(claimed); }
                    // During cold startup the client may have finished waiting
                    // before WPF dispatched the request. Don't orphan a reply.
                    if (requestExpiry!=0 && requestExpiry<=Now) continue;
                    var path = Path.Combine(Root, $"response-{id}.json");
                    try {
                        File.WriteAllBytes(path + ".tmp", JsonSerializer.SerializeToUtf8Bytes(reply));
                        if (frameExpiry==0 || Now<frameExpiry) File.Move(path + ".tmp", path, true);
                    } finally { File.Delete(path + ".tmp"); }
                    if (frameExpiry!=0) _=ExpireFrameReply(path,frameExpiry);
                    // A normal window close may exit the process before the dispatcher returns.
                    // Publish the acknowledgement first. A cancelled close leaves MAA running.
                    if (close is not null)
                        await OnUi(() => Gui.CloseIfStillIdle(close));
                    if (change is not null)
                        await OnUi(() => Gui.RestartWithProfile(change));
                }
            }
            catch (Exception) { await Task.Delay(500); }
            await Task.Delay(120);
        }
    }

    static async Task ExpireFrameReply(string path,double expires)
    {
        // Normally rpc consumes and deletes the reply. Don't leave an account screen
        // behind when the reader exits early or times out during the transfer.
        await Task.Delay(TimeSpan.FromSeconds(Math.Max(0,expires-Now))).ConfigureAwait(false);
        for (int i=0;i<4;i++) {
            try { File.Delete(path); return; } catch(IOException) { await Task.Delay(100); }
        }
    }

    // The application exists before the root XAML namescope and its view model.
    // Retry only during startup; subsequent title changes use PropertyChanged.
    static async Task AttachLabelsWhenReady()
    {
        for (int i=0;i<180;i++) {
            try { if ((bool)await OnUi(InjectionLabel.Attach)) return; }
            catch (Exception) { /* The root window may not exist yet. */ }
            await Task.Delay(500);
        }
    }

    internal static Task<object> OnUi(Func<object> action)
    {
        var app = Type.GetType("System.Windows.Application, PresentationFramework")?.GetProperty("Current")?.GetValue(null)
                  ?? throw new Exception("MAA GUI 尚未就绪");
        object dispatcher = Gui.Get(app, "Dispatcher");
        var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action body = () => { try { done.TrySetResult(action()); } catch (Exception e) { done.TrySetException(e); } };
        dispatcher.GetType().GetMethod("InvokeAsync", [typeof(Action)])!.Invoke(dispatcher, [body]);
        return done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    }
}
