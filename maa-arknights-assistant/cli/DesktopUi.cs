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
    static F.Form SetupWindow(SetupText title,SetupText body,SetupText? action=null,bool destructive=false,
        SetupText? alternative=null)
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
        var other=alternative==null ? null : new F.Button {
            AutoSize=true, MinimumSize=new(104,32), DialogResult=F.DialogResult.Yes
        };
        if (other!=null) actions.Controls.Add(other);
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
            if (other!=null) other.Text=alternative!.Value.Value;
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
        "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT" => DownloadIssue(false),
        "MAA_DOWNLOAD_PAUSED" => DownloadIssue(true),
        "MAA_INSTALL_BUSY" => new("正在准备 MAA，请稍后再试。","MAA setup is already in progress. Try again when it finishes."),
        "MAA_INVALID_PACKAGE" => new("未能核对安装包。请选择对应版本的官方完整 ZIP，或重新下载。",
            "The package failed verification. Choose the matching full official ZIP or download it again."),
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

    static string DependencyFolder=>Path.GetDirectoryName(PrivateMaaExe)!;

    static SetupText DownloadIssue(bool paused)
    {
        var saved=MaaProgress.Saved(DependencyFolder);
        string zh=paused ? "已暂停下载。" : "MAA 下载中断，请检查网络连接。";
        string en=paused ? "Download paused." : "MAA download interrupted. Check your connection.";
        if (saved!=null)
        {
            zh+=$"已保存 {saved.Amount}。";
            en+=$" Saved {saved.Amount}.";
        }
        return new(zh+"下次打开 AA# 时可继续。",en+" Open AA# again to continue.");
    }

    static F.Form DependencyPrompt(MaaProgress? saved,SetupText? warning)
    {
        bool full=saved!=null && saved.Bytes==saved.Total;
        SetupText body=saved==null
            ? new("请选择如何安装所需依赖（MAA）。完成后会自动打开 MAA。",
                "Choose how to install MAA. It will open when setup finishes.")
            : full ? new("已保存 MAA 安装包。校验失败时会重新下载。",
                "The MAA package is saved. AA# will download it again if verification fails.")
            : new($"上次已保存 MAA 的 {saved.Amount}（{saved.Percent}%）。",
                $"Saved {saved.Amount} ({saved.Percent}%) of MAA.");
        SetupText primary=saved==null ? new("下载并安装","Download and install") :
            full ? new("校验并安装","Verify and install") : new("继续下载","Resume download");
        string zip=MaaZipName(WindowsArch);
        string info=zip+"  ·  "+MaaProgress.Size(MaaAsset(WindowsArch).Size);
        return SetupWindow(new("安装依赖","Install dependency"),
            new((warning==null ? "" : warning.Value.Chinese+"\n\n")+body.Chinese+"\n\n"+info,
                (warning==null ? "" : warning.Value.English+"\n\n")+body.English+"\n\n"+info),
            primary,alternative:new("选择本地 ZIP…","Use local ZIP…"));
    }

    static bool ChooseDependency(MaaProgress? saved,SetupText? warning,out string? archive)
    {
        archive=null;
        while (true)
        {
            using var prompt=DependencyPrompt(saved,warning);
            var choice=prompt.ShowDialog();
            if (choice==F.DialogResult.OK) return true;
            if (choice!=F.DialogResult.Yes) return false;
            using var pick=new F.OpenFileDialog {
                Title=(setupChinese ? "选择官方完整包 " : "Choose the full official package ")+MaaZipName(WindowsArch),
                Filter="ZIP (*.zip)|*.zip", CheckFileExists=true, Multiselect=false,
                AddToRecent=false, RestoreDirectory=true
            };
            if (pick.ShowDialog()!=F.DialogResult.OK) continue;
            archive=pick.FileName;
            return true;
        }
    }

    sealed class DependencyWindow : F.Form
    {
        readonly F.Label title=new() { AutoSize=true, Anchor=F.AnchorStyles.Left, UseMnemonic=false };
        readonly F.Label percent=new() { AutoSize=true, Anchor=F.AnchorStyles.Right };
        readonly F.ProgressBar bar=new() { Dock=F.DockStyle.Fill, Height=14, Margin=new F.Padding(3,12,3,10) };
        readonly F.Label detail=new() { AutoSize=true, MinimumSize=new(400,0), MaximumSize=new(400,0),
            Margin=new F.Padding(3,0,3,14), UseMnemonic=false };
        readonly F.Button pauseButton=new() { AutoSize=true, Anchor=F.AnchorStyles.Right, MinimumSize=new(104,32) };
        readonly CancellationTokenSource pause;
        bool finished;

        public void Finish()
        {
            finished=true;
            Close();
        }

        public DependencyWindow(CancellationTokenSource pause)
        {
            this.pause=pause;
            Text=setupChinese ? "安装 AA#" : "AA# Setup";
            StartPosition=F.FormStartPosition.CenterScreen;
            FormBorderStyle=F.FormBorderStyle.FixedDialog;
            MaximizeBox=false;
            AutoScaleMode=F.AutoScaleMode.Dpi;
            Padding=new F.Padding(18);
            AutoSize=true;
            AutoSizeMode=F.AutoSizeMode.GrowAndShrink;
            var panel=new F.TableLayoutPanel { AutoSize=true, AutoSizeMode=F.AutoSizeMode.GrowAndShrink,
                Dock=F.DockStyle.Fill, ColumnCount=2, RowCount=4, Margin=F.Padding.Empty };
            panel.ColumnStyles.Add(new F.ColumnStyle(F.SizeType.Percent,100));
            panel.ColumnStyles.Add(new F.ColumnStyle(F.SizeType.AutoSize));
            Controls.Add(panel);
            panel.Controls.Add(title,0,0);
            panel.Controls.Add(percent,1,0);
            panel.Controls.Add(bar,0,1);
            panel.SetColumnSpan(bar,2);
            panel.Controls.Add(detail,0,2);
            panel.SetColumnSpan(detail,2);
            panel.Controls.Add(pauseButton,1,3);
            pauseButton.Text=setupChinese ? "暂停下载" : "Pause download";
            pauseButton.Enabled=false;
            pauseButton.Click+=(_,_)=>RequestPause();
            title.Text=setupChinese ? "正在准备 MAA" : "Preparing MAA";
            detail.Text=setupChinese ? "安装完成后会自动打开 MAA。" : "MAA will open when setup finishes.";
            bar.AccessibleName=setupChinese ? "MAA 安装包" : "MAA package";
            bar.Style=F.ProgressBarStyle.Marquee;
            FormClosing+=(_,e)=>{
                if (finished || e.CloseReason!=F.CloseReason.UserClosing) return;
                e.Cancel=true;
                RequestPause();
            };
        }

        public void RequestPause()
        {
            if (!pauseButton.Enabled || finished) return;
            pauseButton.Enabled=false;
            pause.Cancel();
            title.Text=setupChinese ? "正在保存下载进度" : "Saving progress";
        }

        public void Display(MaaProgress state)
        {
            if (pause.IsCancellationRequested || finished) return;
            title.Text=state.Heading(setupChinese);
            bool measure=state.FileCount>0 || state.Step is MaaStep.Connecting or MaaStep.Downloading or MaaStep.Copying;
            bar.Style=measure ? F.ProgressBarStyle.Continuous : F.ProgressBarStyle.Marquee;
            bar.Value=measure ? state.StagePercent : 0;
            percent.Text=measure ? $"{state.StagePercent}%" : "";
            bar.AccessibleName=title.Text;
            pauseButton.Enabled=state.CanPause;
            if (!measure) detail.Text=setupChinese ? "安装完成后会自动打开 MAA。" : "MAA will open when setup finishes.";
            else detail.Text=state.Detail(setupChinese);
        }
    }

    static Obj InstallPrivateMaa(string? archive)
    {
        using var pause=new CancellationTokenSource();
        using var dialog=new DependencyWindow(pause);
        using var timer=new F.Timer { Interval=120 };
        Obj? result=null;
        MaaProgress? pending=null;
        // Keep only the latest measurement. A fast connection must not fill
        // the window's message queue with thousands of progress callbacks.
        timer.Tick+=(_,_)=>{
            if (Interlocked.Exchange(ref pending,null) is {} update) dialog.Display(update);
        };
        dialog.Shown+=async (_,_)=>{
            timer.Start();
            try
            {
                result=await Task.Run(()=>ProvisionPrivateMaa(DependencyFolder,true,archive,
                    report:state=>Interlocked.Exchange(ref pending,state),pause:pause.Token));
            }
            catch(Exception ex) { result=Failure(ex); }
            finally
            {
                timer.Stop();
                dialog.Finish();
            }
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
                        new("为当前 Windows 用户安装 AA#，在开始菜单中添加快捷方式，并在可用时将 aa# 命令加入用户 PATH。\n\n首次启动时可下载所需依赖（MAA），也可使用已有的官方 ZIP。",
                            "Install AA# for this Windows account, add a Start menu shortcut and add the aa# command to your user PATH if available.\n\nOn first launch, download MAA or choose a local official ZIP."),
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
                if (tray) return 1;
                if (MaaTransferView.Read(Path.GetDirectoryName(DependencyFolder)!) is {} pending)
                {
                    SetupMessage(new(pending.Summary(true)+"。请等待已启动的安装完成。",
                        pending.Summary(false)+". Wait for the current setup to finish."));
                    return 1;
                }
                SetupText? warning=null;
                while (true)
                {
                    if (!ChooseDependency(MaaProgress.Saved(DependencyFolder),warning,out var archive)) return 1;
                    maa=InstallPrivateMaa(archive);
                    if (Str(maa,"code") is "MAA_DOWNLOAD_FAILED" or "MAA_DOWNLOAD_TIMEOUT")
                        warning=new("下载中断。检查网络后可再次尝试，也可以选择本地 ZIP。",
                            "Download interrupted. Check your connection and try again or use a local ZIP.");
                    else if (Str(maa,"code")=="MAA_INVALID_PACKAGE") warning=SetupError(maa,DependencyFailure);
                    else break;
                }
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
