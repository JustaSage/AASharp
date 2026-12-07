// SPDX-License-Identifier: CC0-1.0
using F=System.Windows.Forms;
using D=System.Drawing;
using Microsoft.Win32;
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
            if (F.MessageBox.Show("Remove AA# from this Windows account?\nMAA, games, emulators and user data will be kept.",
                "Uninstall AA#",F.MessageBoxButtons.YesNo,F.MessageBoxIcon.Question)!=F.DialogResult.Yes) return 1;
        }
        Obj result;
        try { result=UninstallAssistant(new(){["quiet"]=quiet}); }
        catch(Exception ex) { result=Failure(ex); }
        if (!quiet && !Flag(result,"ok"))
            F.MessageBox.Show("Could not remove AA#. Exit AA# from the tray and wait for active tasks to finish, then try again.",
                "Uninstall AA#",F.MessageBoxButtons.OK,F.MessageBoxIcon.Warning);
        return Flag(result,"ok")?0:1;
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
                var result=InstallAssistant(new(){["terminal"]=true});
                Require(Flag(result,"ok"),"Installation failed");
                if (Str(result,"terminal_state")!="registered")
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
        // Return the terminal to the user while the desktop owns the session.
        if (!tray && Environment.GetCommandLineArgs().Length==1 && GetConsoleProcessList(new uint[2],2)>1)
        {
            using var desktop=Process.Start(new ProcessStartInfo(Self){UseShellExecute=false,CreateNoWindow=true,
                ArgumentList={"desktop"}});
            if (desktop==null) return 1;
            Console.WriteLine("Opening AA# and MAA…");
            return 0;
        }
        using var mutex=new Mutex(true,DesktopMutexName,out bool first);
        if (!first) return tray || Flag(DesktopRequest("show",new()),"ok") ? 0 : 1;
        ReconcileWorker();
        using var health=DesktopHealthMarker();
        using var closing=new CancellationTokenSource();
        DesktopOwner=true;
        using var window=new DesktopWindow(tray);
        _=window.Handle;
        ShowDesktop=()=>window.BeginInvoke(window.Reopen);
        var servers=Enumerable.Range(0,4).Select(_=>Task.Run(()=>ServeDesktop(closing.Token))).ToArray();
        try { F.Application.Run(window); }
        finally {
            closing.Cancel();
            Task.WaitAll(servers,TimeSpan.FromSeconds(2));
            ShowDesktop=null;
            DesktopOwner=false;
            mutex.ReleaseMutex();
        }
        return 0;
    }

    sealed class DesktopWindow : F.Form
    {
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        static string StartCommand => $"\"{Self}\" desktop --tray";
        readonly F.NotifyIcon icon=new(){Icon=D.SystemIcons.Application,Text="AA#",Visible=true};
        readonly F.Label summary=new(){Text="Checking your setup…",AutoSize=false,AutoEllipsis=true};
        readonly F.Timer timer=new(){Interval=1000};
        readonly F.Button open,setup,check;
        readonly F.CheckBox access,login;
        bool quit,busy;
        bool hiddenAtStart;
        string last="",lastJob="";
        static D.Color Accent => D.Color.FromArgb(0,111,104);

        public DesktopWindow(bool tray)
        {
            hiddenAtStart=tray;
            Text="AA#"; Font=new D.Font("Segoe UI",10); StartPosition=F.FormStartPosition.CenterScreen;
            FormBorderStyle=F.FormBorderStyle.FixedSingle; MaximizeBox=false;
            AutoScaleMode=F.AutoScaleMode.Dpi; AutoScaleDimensions=new D.SizeF(96,96);
            ClientSize=new D.Size(536,354); BackColor=D.Color.White;
            var header=new F.Label{Text="   AA#   /   Arknights Assistant",Font=new D.Font("Segoe UI Semibold",15),
                BackColor=D.Color.FromArgb(23,38,54),ForeColor=D.Color.White,TextAlign=D.ContentAlignment.MiddleLeft};
            Add(header,0,0,536,64);
            summary.ForeColor=D.Color.FromArgb(26,46,60);
            Add(summary,24,83,488,60);
            open=Button("Open MAA",24,146,146,async()=>await Open());
            open.BackColor=Accent; open.ForeColor=D.Color.White;
            setup=Button("Set up",181,146,151,()=> {
                if (F.MessageBox.Show("Check this PC and install missing components for AA# and Arknights? This may download MAA, MuMu or the game. No daily tasks will run.",
                    "Set up AA#",F.MessageBoxButtons.OKCancel)!=F.DialogResult.OK) return;
                QueueSetup(new(){["resume"]=setup!.Text=="Resume"});
                RefreshStatus();
            });
            check=Button("Check game",343,146,169,async()=>await Work("verify",()=>Cli.Invoke("verify",new())));
            access=new F.CheckBox{Text="Allow local MCP control for this session"};
            Add(access,24,201,490,28);
            access.CheckedChanged+=(_,_)=>AllowMcp=access.Checked;
            login=new F.CheckBox{Text="Start in the tray when I sign in"};
            Add(login,24,231,490,28);
            try {
                using var run=Registry.CurrentUser.OpenSubKey(RunKey);
                var value=run?.GetValue("AASharp");
                login.Checked=Equals(value,StartCommand);
                login.Enabled=value==null || login.Checked;
            } catch(Exception) { login.Enabled=false; }
            login.CheckedChanged+=(_,_)=> {
                try {
                    using var run=Registry.CurrentUser.CreateSubKey(RunKey);
                    var value=run.GetValue("AASharp");
                    if (value!=null && !Equals(value,StartCommand)) throw new InvalidOperationException();
                    if (login.Checked) run.SetValue("AASharp",StartCommand);
                    else run.DeleteValue("AASharp",false);
                } catch(Exception) { login.Enabled=false; summary.Text="Could not change the sign-in setting."; }
            };
            Button("Copy MCP config",24,285,180,()=> {
                try { F.Clipboard.SetText(Json(McpConfig())); summary.Text="Copied. Paste it into your MCP client."; }
                catch(Exception) { summary.Text="Clipboard unavailable. Try again."; }
            });
            Button("Hide to tray",219,285,151,Hide);
            Button("Exit",384,285,128,ExitDesktop);
            var menu=new F.ContextMenuStrip();
            menu.Items.Add("Open AA#",null,(_,_)=>Reopen());
            menu.Items.Add("Exit",null,(_,_)=>ExitDesktop());
            icon.ContextMenuStrip=menu;
            icon.DoubleClick+=(_,_)=>Reopen();
            Shown+=async(_,_)=> {
                if (tray) return;
                else await Open();
            };
            FormClosing+=(_,e)=> {
                if (!quit && e.CloseReason==F.CloseReason.UserClosing) { e.Cancel=true; Hide(); }
            };
            FormClosed+=(_,_)=> { timer.Dispose(); icon.Visible=false; icon.Dispose(); menu.Dispose(); };
            timer.Tick+=(_,_)=>RefreshStatus();
            timer.Start();
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value && hiddenAtStart) { hiddenAtStart=false; summary.Text="AA# is ready."; value=false; }
            base.SetVisibleCore(value);
        }

        void Add(F.Control item,int x,int y,int w,int h)
        {
            item.SetBounds(x,y,w,h);
            Controls.Add(item);
        }
        F.Button Button(string label,int x,int y,int w,Action action)
        {
            var item=new F.Button{Text=label,FlatStyle=F.FlatStyle.Flat,BackColor=D.Color.FromArgb(232,241,242)};
            item.FlatAppearance.BorderSize=0;
            item.Click+=(_,_)=>action();
            Add(item,x,y,w,40);
            return item;
        }
        public async void Reopen() { Show(); WindowState=F.FormWindowState.Normal; Activate(); if (!busy && !SettingUp) await Open(); }
        async Task Open() => await Work("open",()=> {
            if (Active()) return Cli.Invoke("status",new());
            var maa=EnsureMaa(false);
            if (!Flag(maa,"registered")) return Problem("MAA_NOT_REGISTERED","Select Set up to prepare MAA.");
            return OpenMaa();
        });
        async Task Work(string action,Func<Obj> work)
        {
            if (busy || SettingUp) return;
            busy=true;
            summary.Text=action=="open"?"Opening MAA…":"Checking the game screen…";
            RefreshStatus();
            try {
                var result=await Task.Run(work);
                summary.Text=Str(result,"code")=="MAA_NOT_REGISTERED" ? "Select Set up to prepare MAA on this PC." : Human(action,result);
            } catch(Exception e) { summary.Text=Human(action,Failure(e)); }
            finally { busy=false; RefreshStatus(); }
        }
        void RefreshStatus()
        {
            Obj? snapshot;
            lock(OperationGate) snapshot=SetupStatus;
            bool pending=Str(snapshot,"state")=="preparing";
            check.Enabled=open.Enabled=setup.Enabled=!busy && !pending;
            if (busy) return;
            string change=Str(snapshot,"id")+Str(snapshot,"state");
            if (snapshot!=null && change!=last) {
                last=change;
                summary.Text=pending?"Preparing your game. You can hide this window.":Human("setup",snapshot);
                setup.Text=Str(snapshot,"next_action")=="resume"?"Resume":"Set up";
            }
            try {
                var job=Current();
                string j=Str(job,"id")+Str(job,"state");
                if (j!=lastJob && Str(job,"id")!="" && (lastJob!="" || ActiveStates.Contains(Str(job,"state"))))
                    summary.Text="Task  ·  "+StateName(Str(job,"state"));
                lastJob=j;
            } catch(IOException) { }
        }
        void ExitDesktop()
        {
            if (busy || SettingUp || Active()) {
                Show(); Activate(); summary.Text="A task is still running. Hide this window or wait for it to finish."; return;
            }
            quit=true; Close();
        }
    }
}
