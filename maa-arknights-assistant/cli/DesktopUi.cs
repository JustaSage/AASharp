// SPDX-License-Identifier: CC0-1.0
using F=System.Windows.Forms;
using System.Runtime.InteropServices;

namespace AASharp;

internal static partial class Cli
{
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern uint GetConsoleProcessList([Out] uint[] list,uint count);
    [DllImport("kernel32.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool FreeConsole();

    // Pass the selection only to the newly installed launcher. Do not change
    // Windows, the CLI protocol or the language of MAA itself.
    const string SetupLanguageKey="AASHARP_SETUP_LANGUAGE";
    static bool setupChinese;
    readonly record struct SetupText(string Chinese,string English)
    {
        public string Value => setupChinese ? Chinese : English;
    }

    static void PrepareWindow()
    {
        if (GetConsoleProcessList(new uint[2],2)==1) FreeConsole();
        F.Application.SetHighDpiMode(F.HighDpiMode.PerMonitorV2);
        F.Application.EnableVisualStyles();
        setupChinese=Environment.GetEnvironmentVariable(SetupLanguageKey) switch {
            "zh"=>true, "en"=>false, _=>CultureInfo.CurrentUICulture.TwoLetterISOLanguageName=="zh"
        };
        Environment.SetEnvironmentVariable(SetupLanguageKey,null);
    }

    // A native MessageBox always takes its button captions from Windows. Keep
    // every caption in the selected language, including on a mixed-language OS.
    static F.Form SetupWindow(SetupText title,SetupText body,SetupText? action=null,bool destructive=false)
    {
        var dialog=new F.Form {
            StartPosition=F.FormStartPosition.CenterScreen, FormBorderStyle=F.FormBorderStyle.FixedDialog,
            MaximizeBox=false, MinimizeBox=false, AutoSize=true, AutoSizeMode=F.AutoSizeMode.GrowAndShrink,
            AutoScaleMode=F.AutoScaleMode.Dpi, Padding=new F.Padding(18)
        };
        var panel=new F.TableLayoutPanel {
            AutoSize=true, AutoSizeMode=F.AutoSizeMode.GrowAndShrink, Dock=F.DockStyle.Fill,
            ColumnCount=2, RowCount=3, Margin=F.Padding.Empty
        };
        dialog.Controls.Add(panel);
        var heading=new F.Label { AutoSize=true, Anchor=F.AnchorStyles.Left, Text="AA#  "+BuildVersion.Split('+')[0] };
        var language=new F.ComboBox {
            DropDownStyle=F.ComboBoxStyle.DropDownList, Anchor=F.AnchorStyles.Right, Width=125,
            AccessibleName="语言 / Language", TabIndex=0
        };
        language.Items.AddRange(["简体中文","English"]);
        var message=new F.Label {
            AutoSize=true, MinimumSize=new(400,0), MaximumSize=new(400,0),
            Margin=new F.Padding(3,18,3,18), UseMnemonic=false
        };
        var actions=new F.FlowLayoutPanel {
            AutoSize=true, AutoSizeMode=F.AutoSizeMode.GrowAndShrink, WrapContents=false,
            Anchor=F.AnchorStyles.Right, Margin=F.Padding.Empty, TabIndex=1
        };
        var accept=new F.Button { AutoSize=true, MinimumSize=new(92,32), DialogResult=F.DialogResult.OK };
        var cancel=new F.Button { AutoSize=true, MinimumSize=new(92,32), DialogResult=F.DialogResult.Cancel, Visible=action!=null };
        actions.Controls.AddRange([accept,cancel]);
        panel.Controls.Add(heading,0,0);
        panel.Controls.Add(language,1,0);
        panel.Controls.Add(message,0,1);
        panel.SetColumnSpan(message,2);
        panel.Controls.Add(actions,0,2);
        panel.SetColumnSpan(actions,2);
        dialog.AcceptButton=destructive ? cancel : accept;
        dialog.CancelButton=action!=null ? cancel : accept;
        dialog.Shown+=(_,_)=>{ if (destructive) cancel.Select(); else accept.Select(); };
        language.SelectedIndexChanged+=(_,_)=>{
            setupChinese=language.SelectedIndex==0;
            dialog.Text=title.Value;
            message.Text=body.Value;
            accept.Text=action?.Value ?? (setupChinese ? "确定" : "OK");
            cancel.Text=setupChinese ? "取消" : "Cancel";
        };
        language.SelectedIndex=setupChinese ? 0 : 1;
        return dialog;
    }

    static bool ConfirmSetup(SetupText title,SetupText body,SetupText action,bool destructive=false)
    {
        using var dialog=SetupWindow(title,body,action,destructive);
        return dialog.ShowDialog()==F.DialogResult.OK;
    }

    static void SetupMessage(SetupText body)
    {
        using var dialog=SetupWindow(new("AA#","AA#"),body);
        dialog.ShowDialog();
    }

    static SetupText SetupError(Obj result,SetupText fallback) => Str(result,"code") switch {
        "VERSION_CONFLICT" when result["version_relation"]!=null => new(Str(result,"message"),HumanFailure("install",result)),
        "MAA_DESTINATION_OCCUPIED" or "MAA_TARGET_CHANGED" => new(
            "无法核验 MAA 安装目录，已保留原文件。请检查目录后重试。",
            "Could not verify the MAA installation folder. Check the folder and try again. Your files were kept."),
        "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT" => new(
            "MAA 下载失败。请检查网络连接后重试。","Could not download MAA. Check your connection and try again."),
        "MAA_INSTALL_BUSY" => new("正在准备 MAA，请稍后再试。","MAA setup is already in progress. Try again when it finishes."),
        "MAA_INVALID_PACKAGE" => new("MAA 安装包校验失败，请重新下载。","The MAA package failed verification. Download it again."),
        "BUSY" or "DESKTOP_RUNNING" or "BINARY_BUSY" or "GUI_BUSY" => new(
            "请等待任务结束，退出 MAA 后重试。","Wait for tasks to finish, then exit MAA and try again."),
        "PERMISSION_DENIED" => new("访问被拒绝。请检查当前用户的文件权限。","Access denied. Check your account's file permissions."),
        _=>fallback
    };

    static readonly SetupText OpenFailure=new(
        "无法打开 AA#。请等任务结束后退出 MAA，再从开始菜单打开 AA#。",
        "AA# could not open. When tasks finish, exit MAA and reopen AA# from the Start menu.");
    static readonly SetupText InstallFailureText=new(
        "安装未完成。请关闭 AA#，并确认当前用户可以写入本地应用数据目录。",
        "Setup could not finish. Close AA# and check that you can write to Local AppData.");
    static readonly SetupText DependencyFailure=new(
        "未能完成 MAA 安装。请检查可用磁盘空间和安装目录后重试。",
        "MAA setup could not finish. Check the available disk space and installation folder, then try again.");

    static int UninstallInteractive(bool quiet)
    {
        if (!quiet)
        {
            PrepareWindow();
            if (!ConfirmSetup(new("卸载 AA#","Uninstall AA#"),
                new("将移除 AA# 及其安装的依赖（MAA）。个人数据和另行安装的 MAA 会保留。",
                    "Remove AA# and the MAA dependency it installed? Your personal files and other MAA installations will be kept."),
                new("卸载","Uninstall"),destructive:true)) return 1;
        }
        Obj result;
        try { result=UninstallAssistant(new(){["quiet"]=quiet}); }
        catch(Exception ex) { result=Failure(ex); }
        if (!quiet && !Flag(result,"ok"))
            SetupMessage(SetupError(result,new("无法卸载 AA#。请等任务结束后退出 MAA，再重试。",
                "Could not uninstall AA#. Exit MAA after active tasks finish, then try again.")));
        return Flag(result,"ok")?0:1;
    }

    static Obj InstallPrivateMaa()
    {
        using var dialog=new F.Form {
            Text=setupChinese ? "安装 AA#" : "AA# Setup", Width=460, Height=155, StartPosition=F.FormStartPosition.CenterScreen,
            FormBorderStyle=F.FormBorderStyle.FixedDialog, ControlBox=false, AutoScaleMode=F.AutoScaleMode.Dpi,
            Padding=new F.Padding(18)
        };
        dialog.Controls.Add(new F.Label { Dock=F.DockStyle.Fill, AutoSize=false,
            Text=setupChinese ? "正在下载并校验所需依赖（MAA）。\n完成后会自动打开 MAA。"
                : "Downloading and verifying the required dependency (MAA).\nMAA will open when setup finishes." });
        dialog.Controls.Add(new F.ProgressBar { Dock=F.DockStyle.Bottom, Style=F.ProgressBarStyle.Marquee });
        Obj? result=null;
        dialog.Shown+=async (_,_)=>{
            try { result=await Task.Run(()=>EnsureMaa(true)); }
            catch(Exception ex) { result=Failure(ex); }
            finally { dialog.Close(); }
        };
        dialog.ShowDialog();
        return result ?? Problem("CANCELLED","安装已取消");
    }

    static int RunDesktop(bool tray,bool installer)
    {
        PrepareWindow();
        if (installer)
        {
            try
            {
                var preview=Distribution.PreviewLocalUpgrade(Self,BuildVersion);
                if (preview!=null && !Flag(preview,"ok")) { SetupMessage(SetupError(preview,InstallFailureText)); return 1; }
                bool current=Str(preview,"state")=="current";
                bool upgrade=Str(preview,"state")=="upgrade_available";
                bool confirmed=current
                    ? ConfirmSetup(new("打开 AA#","Open AA#"),
                        new("此版本已安装，可以直接打开 AA#。","This version is already installed. You can open AA# now."),
                        new("打开 AA#","Open AA#"))
                    : upgrade
                    ? ConfirmSetup(new("更新 AA#","Update AA#"),
                        new("请等任务完成并退出 MAA。更新时会同步已安装的官方助手说明，保留你改过的文件。完成后将打开 AA#。",
                            "Wait for tasks to finish and exit MAA. The update refreshes official assistant guides, keeps your edits and opens AA#."),
                        new("更新并打开","Update and open"))
                    : ConfirmSetup(new("安装 AA#","Install AA#"),
                        new("为当前 Windows 用户安装 AA#，在开始菜单中添加快捷方式，并在可用时将 aa# 命令加入用户 PATH。\n\n首次启动时将提示下载所需依赖（MAA）。",
                            "Install AA# for this Windows account, add a Start menu shortcut and add the aa# command to your user PATH if available.\n\nOn first launch, you’ll be asked to download MAA."),
                        new("安装并打开","Install and open"));
                if (!confirmed) return 0;
                Obj result;
                if (current)
                {
                    // "Open" never grants permission to install a different version.
                    var verified=Distribution.PreviewLocalUpgrade(Self,BuildVersion);
                    if (verified==null || Str(verified,"state")!="current")
                    {
                        SetupMessage(new("安装记录已变化，请重新打开安装包。","The installation changed. Reopen the installer."));
                        return 1;
                    }
                    result=verified;
                }
                else result=upgrade ? InstallAssistant(new(){["upgrade"]=true})
                    : InstallAssistant(new(){["terminal"]=true});
                if (!Flag(result,"ok")) { SetupMessage(SetupError(result,InstallFailureText)); return 1; }
                if (!current && !Flag(result,"legacy_command") && Str(result,"terminal_state")!="registered")
                    SetupMessage(new("AA# 已安装，原有终端设置已保留。请从开始菜单打开 AA#。",
                        "AA# is installed. Your existing terminal settings were kept. Open AA# from the Start menu."));
                using var app=Process.Start(new ProcessStartInfo(Str(result,"path")) { UseShellExecute=false, CreateNoWindow=true,
                    ArgumentList={"desktop"}, Environment={[SetupLanguageKey]=setupChinese ? "zh" : "en"} }) ?? throw new IOException();
                return 0;
            }
            catch(Exception) {
                SetupMessage(InstallFailureText);
                return 1;
            }
        }
        try
        {
            var maa=EnsureMaa(false);
            if (!Flag(maa,"ok"))
            {
                if (!tray) SetupMessage(SetupError(maa,DependencyFailure));
                return 1;
            }
            if (!Flag(maa,"registered"))
            {
                if (tray || !ConfirmSetup(new("下载依赖","Download dependency"),
                    new("是否下载并安装所需依赖（MAA）？完成后会自动打开 MAA。",
                        "AA# needs to download and install MAA. MAA will open when setup finishes."),
                    new("下载并安装","Download and install"))) return 1;
                maa=InstallPrivateMaa();
                if (!Flag(maa,"registered")) {
                    SetupMessage(SetupError(maa,DependencyFailure));
                    return 1;
                }
            }
            var existing=DesktopRequest("desktop-status",new());
            if (!Flag(existing,"ok"))
            {
                if (Str(existing,"code")!="DESKTOP_REQUIRED") {
                    if (!tray) SetupMessage(SetupError(existing,OpenFailure));
                    return 1;
                }
                if (Active()) ReconcileWorker();
                OpenMaa();
            }
            var status=WaitForDesktop();
            if (!Flag(status,"ok") || Str(status,"host")!="MAA")
            {
                if (!tray) SetupMessage(SetupError(status,OpenFailure));
                return 1;
            }
            if (!tray) DesktopRequest("show",new());
            return 0;
        }
        catch(Exception e)
        {
            if (!tray) SetupMessage(SetupError(Failure(e),OpenFailure));
            return 1;
        }
    }
}
