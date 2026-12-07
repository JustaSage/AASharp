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

    static void PrepareWindow()
    {
        if (GetConsoleProcessList(new uint[2],2)==1) FreeConsole();
        F.Application.SetHighDpiMode(F.HighDpiMode.PerMonitorV2);
        F.Application.EnableVisualStyles();
    }

    static int UninstallInteractive(bool quiet)
    {
        if (!quiet)
        {
            PrepareWindow();
            if (F.MessageBox.Show("Remove AA# and its private copy of MAA?\nPersonal files and separate MAA installations will be kept.",
                "Uninstall AA#",F.MessageBoxButtons.YesNo,F.MessageBoxIcon.Question)!=F.DialogResult.Yes) return 1;
        }
        Obj result;
        try { result=UninstallAssistant(new(){["quiet"]=quiet}); }
        catch(Exception ex) { result=Failure(ex); }
        if (!quiet && !Flag(result,"ok"))
            F.MessageBox.Show("Could not remove AA#. Exit MAA after active tasks finish, then try again.",
                "Uninstall AA#",F.MessageBoxButtons.OK,F.MessageBoxIcon.Warning);
        return Flag(result,"ok")?0:1;
    }

    static Obj InstallPrivateMaa()
    {
        using var dialog=new F.Form {
            Text="AA# Setup", Width=460, Height=145, StartPosition=F.FormStartPosition.CenterScreen,
            FormBorderStyle=F.FormBorderStyle.FixedDialog, ControlBox=false, AutoScaleMode=F.AutoScaleMode.Dpi,
            Padding=new F.Padding(18)
        };
        dialog.Controls.Add(new F.Label { Dock=F.DockStyle.Fill, AutoSize=false,
            Text="Downloading and verifying a private copy of MAA.\nMAA will open when setup finishes." });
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
            if (F.MessageBox.Show("Install AA# for this Windows account and open it?\n\nSetup adds a Start menu shortcut and the aa# command to your user PATH if available. Remove AA# later in Settings > Apps.",
                "Install AA#",F.MessageBoxButtons.OKCancel,F.MessageBoxIcon.Information)!=F.DialogResult.OK) return 0;
            try
            {
                var current=InstalledAssistant(new());
                var result=Flag(current,"ok") ? InstallAssistant(new(){["upgrade"]=true})
                    : InstallAssistant(new(){["terminal"]=true});
                Require(Flag(result,"ok"),"Installation failed");
                if (!Flag(result,"legacy_command") && Str(result,"terminal_state")!="registered")
                    F.MessageBox.Show("AA# is installed. Your existing terminal settings were kept. Use the Start menu to open this version.","AA#");
                using var app=Process.Start(new ProcessStartInfo(Str(result,"path")) { UseShellExecute=false, CreateNoWindow=true,
                    ArgumentList={"desktop"} }) ?? throw new IOException();
                return 0;
            }
            catch(Exception) {
                F.MessageBox.Show("Installation could not finish. Check that AA# is closed and your account can write to Local AppData.","AA#");
                return 1;
            }
        }
        try
        {
            var maa=EnsureMaa(false);
            if (!Flag(maa,"ok"))
            {
                if (!tray) F.MessageBox.Show(HumanFailure("setup",maa),"AA#");
                return 1;
            }
            if (!Flag(maa,"registered"))
            {
                if (tray || F.MessageBox.Show("Download a private copy of MAA for AA#?\nYour other MAA installations and settings will stay separate.",
                    "AA#",F.MessageBoxButtons.OKCancel,F.MessageBoxIcon.Question)!=F.DialogResult.OK) return 1;
                maa=InstallPrivateMaa();
                if (!Flag(maa,"registered")) {
                    F.MessageBox.Show(HumanFailure("setup",maa),"AA#");
                    return 1;
                }
            }
            var existing=DesktopRequest("desktop-status",new());
            if (!Flag(existing,"ok"))
            {
                if (Str(existing,"code")!="DESKTOP_REQUIRED") return PrintResult("open",existing,false);
                if (Active()) ReconcileWorker();
                OpenMaa();
            }
            var status=DesktopRequest("desktop-status",new());
            if (!Flag(status,"ok") || Str(status,"host")!="MAA")
            {
                if (!tray) F.MessageBox.Show("Close the MAA window opened by AA# when idle, then reopen AA#.","AA#");
                return 1;
            }
            if (!tray) DesktopRequest("show",new());
            return 0;
        }
        catch(Exception e)
        {
            if (!tray) F.MessageBox.Show(HumanFailure("open",Failure(e)),"AA#");
            return 1;
        }
    }
}
