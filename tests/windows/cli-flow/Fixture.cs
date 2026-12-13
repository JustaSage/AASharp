// SPDX-License-Identifier: CC0-1.0 OR AGPL-3.0-only
namespace AASharp;

internal static partial class Cli
{
    internal static int TestProtectedPage()
    {
        DesktopOwner=true;
        AllowMcp=false;
        while (Console.ReadLine() is string line)
        {
            var message=JsonNode.Parse(line)!.AsObject();
            var input=message["input"]!.AsObject();
            Obj result;
            switch (Str(message,"op"))
            {
                case "preview":
                    var plan=PreviewOnHost(input,PageReviews);
                    var selection=ProtectedSelection(plan);
                    if (input.ContainsKey("remaining_from"))
                    {
                        string source=Str(input,"remaining_from");
                        selection=RemainingReview.FromPlan(plan,source)?.Take(source,true);
                        if (selection!=null) selection["plan_id"]=Str(plan["start_request"],"plan_id");
                    }
                    result=new Obj { ["selection"]=selection };
                    break;
                case "submit": result=SubmitPageSelection(input); break;
                case "intervene": RecordQueueStart(); result=new Obj {["ok"]=true}; break;
                case "wrong_channel": result=Submit(input); break;
                default: return 2;
            }
            Console.WriteLine(Json(result));
        }
        return 0;
    }

    internal static int TestDesktop()
    {
        using var lifetime = new CancellationTokenSource();
        DesktopOwner = true;
        var listener = Task.Run(() => ServeDesktop(lifetime.Token));
        Console.WriteLine("ready");
        if (Console.ReadLine() != "allow") return 2;
        AllowMcp = true;
        Console.WriteLine("enabled");
        Console.ReadLine();
        lifetime.Cancel();
        listener.GetAwaiter().GetResult();
        return 0;
    }

    // This executable cannot auto-launch MAA: its fixture contains no MAA.exe.
    static string? ReceiptImage=>null; // The synthetic mailbox has no process image.
    static string AppPath() => Path.Combine(Dir, "gui", "MAA.exe");
    static Obj RegisterMaa(Obj candidate) => throw new InvalidOperationException("fixture must not register MAA");
}

internal static class Fixture
{
    public static int Main(string[] args)
    {
        if (args is ["--test-setup-archive",var archive])
        {
            var temp=Directory.CreateTempSubdirectory("AA-setup-status-");
            Environment.SetEnvironmentVariable("MAA_BRIDGE_DIR",temp.FullName);
            Environment.SetEnvironmentVariable("MAA_GUI_EXE",null);
            try
            {
                File.WriteAllText(Path.Combine(temp.FullName,"fixture-only"),"");
                return Cli.CheckSetupArchive(archive);
            }
            finally { temp.Delete(true); }
        }
        var root = Environment.GetEnvironmentVariable("MAA_BRIDGE_DIR");
        if (string.IsNullOrEmpty(root) || !File.Exists(Path.Combine(root, "fixture-only"))) return 2;
        if (args is ["--test-desktop"]) return Cli.TestDesktop();
        if (args is ["--test-protected-page"]) return Cli.TestProtectedPage();
        if (args is ["--test-host"]) return Cli.TestHost();
        if (args is ["--test-emulators"]) return Cli.EmulatorCases();
        if (args is ["--test-schedule"]) return Cli.ScheduleCases();
        if (args is ["--test-bootstrap"]) return Cli.BootstrapCases();
        if (args is ["--test-review",var previous])
        {
            var plan=JsonNode.Parse(Console.ReadLine()!)!.AsObject();
            var review=RemainingReview.FromPlan(plan,previous);
            Console.WriteLine(review?.Take(previous,true)?.ToJsonString() ?? "null");
            return 0;
        }
        if (Path.GetFileName(Environment.ProcessPath) != "adb.exe") return Cli.Main(args);
        // The mock device is already connected. Only the exact read-only queries
        // needed by the list scan are supported. No command is forwarded.
        const string address = "127.0.0.1:19999";
        const string package = "com.hypergryph.arknights";
        switch (args)
        {
            case ["devices"]:
                Console.WriteLine($"List of devices attached\n{address}\tdevice");
                break;
            case ["-s", address, "shell", "getprop", "sys.boot_completed"]:
                Console.WriteLine("1");
                break;
            case ["-s", address, "shell", "dumpsys", "window", "displays"]:
                Console.WriteLine($"Display: mDisplayId=0\n cur=1280x720\n mCurrentFocus=Window{{a u0 {package}/.MainActivity}}");
                break;
            case ["-s", address, "exec-out", "uiautomator", "dump", "/dev/tty"]:
                Console.WriteLine($"""
                    <hierarchy><node package="{package}" resource-id="account_list" scrollable="false" bounds="[40,70][500,600]">
                      <node package="{package}" resource-id="account_name" text="123****1001" bounds="[60,100][300,140]"/>
                      <node package="{package}" resource-id="account_name" text="123****1002" bounds="[60,170][300,210]"/>
                    </node></hierarchy>
                    """);
                break;
            default: return 3;
        }
        return 0;
    }
}
