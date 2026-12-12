// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;
using System.Reflection;

namespace AASharp;

internal static partial class Cli
{
    static object? hostPage;
    static object? hostScreen;
    static string pageMessage="";
    static bool inspecting;

    // A constant, trusted template. Neither MCP input nor user data is parsed as XAML.
    // Load WPF lazily, after MAA's own dependency loader has initialized.
    const string PageMarkup="""
        <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                     xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                     Foreground="{DynamicResource PrimaryTextBrush}" FontSize="14">
          <ScrollViewer VerticalScrollBarVisibility="Auto" HorizontalScrollBarVisibility="Disabled">
            <StackPanel Margin="30,22,30,20" MaxWidth="880">
              <Grid Margin="0,0,0,16">
                <StackPanel Orientation="Horizontal">
                  <TextBlock Text="AA#" FontSize="27" FontWeight="SemiBold" VerticalAlignment="Center"/>
                  <TextBlock x:Name="Version" Margin="12,6,0,0" FontSize="13" Opacity=".68" VerticalAlignment="Center"/>
                </StackPanel>
                <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center">
                  <Ellipse x:Name="Dot" Width="9" Height="9" Fill="#23AE84" Margin="0,0,9,0"/>
                  <TextBlock x:Name="Health" VerticalAlignment="Center" Text="已在 MAA 中运行"/>
                </StackPanel>
              </Grid>
              <Border Background="#0B8096AD" BorderBrush="#338096AD" BorderThickness="1" CornerRadius="8" Padding="18,15">
                <StackPanel>
                  <Grid>
                    <StackPanel>
                      <TextBlock Text="MCP 接入" FontSize="17" FontWeight="SemiBold"/>
                      <TextBlock Margin="0,7,0,0" Opacity=".74" Text="将接入配置粘贴到支持 MCP 的本机助手。"/>
                    </StackPanel>
                    <Button x:Name="Copy" Content="复制接入配置" MinWidth="122" Height="34" HorizontalAlignment="Right" VerticalAlignment="Center"/>
                  </Grid>
                  <CheckBox x:Name="Access" Margin="0,15,0,0" Content="允许本机助手通过 MCP 控制 MAA" IsChecked="True"/>
                </StackPanel>
              </Border>
              <Grid Margin="4,21,4,16">
                <StackPanel>
                  <TextBlock Text="当前任务" FontSize="16" FontWeight="SemiBold"/>
                  <TextBlock x:Name="Progress" Margin="0,7,0,0" Text="空闲" Opacity=".76"/>
                </StackPanel>
                <Button x:Name="Stop" Content="停止任务" MinWidth="104" Height="32" HorizontalAlignment="Right" VerticalAlignment="Center" IsEnabled="False"/>
              </Grid>
              <Border Height="1" Background="#348096AD"/>
              <StackPanel Margin="4,15,4,14">
                <TextBlock Text="MAA 定时执行" FontSize="16" FontWeight="SemiBold"/>
                <TextBlock x:Name="NextTimer" Margin="0,7,0,0" TextWrapping="Wrap" Opacity=".85"/>
                <TextBlock x:Name="TimerNote" Margin="0,4,0,0" TextWrapping="Wrap" Opacity=".72" FontSize="12"/>
              </StackPanel>
              <Border Height="1" Background="#348096AD"/>
              <Grid Margin="4,15,4,12">
                <StackPanel>
                  <TextBlock Text="游戏连接" FontSize="16" FontWeight="SemiBold"/>
                  <TextBlock x:Name="Connection" Margin="0,7,0,0" Opacity=".76" Text="检查当前设备和游戏画面。"/>
                </StackPanel>
                <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center">
                  <Button x:Name="Verify" Content="检查连接" MinWidth="104" Height="32" Margin="0,0,10,0"/>
                  <Button x:Name="Setup" Content="准备环境" MinWidth="104" Height="32"/>
                </StackPanel>
              </Grid>
              <TextBlock x:Name="Message" TextWrapping="Wrap" Margin="4,2,4,6" Opacity=".85"/>
              <StackPanel x:Name="GameResources" Visibility="Collapsed">
                <Border Height="1" Background="#348096AD"/>
                <Grid Margin="4,14,4,14">
                  <Grid.ColumnDefinitions>
                    <ColumnDefinition Width="*"/>
                    <ColumnDefinition Width="Auto"/>
                  </Grid.ColumnDefinitions>
                  <StackPanel>
                    <TextBlock Text="游戏资源" FontSize="16" FontWeight="SemiBold"/>
                    <TextBlock x:Name="ResourceStatus" Margin="0,7,0,0" Opacity=".8" TextWrapping="Wrap"/>
                    <TextBlock x:Name="MirrorNotice" Margin="0,5,0,0" Opacity=".75" Visibility="Collapsed" TextWrapping="Wrap"/>
                  </StackPanel>
                  <Button x:Name="RetryResources" Grid.Column="1" Content="立即重试" Visibility="Collapsed"
                          MinWidth="104" Height="32" VerticalAlignment="Center"/>
                </Grid>
              </StackPanel>
              <Border Height="1" Background="#348096AD"/>
              <Grid x:Name="Announcements" Margin="4,14,4,14" Visibility="Collapsed">
                <CheckBox x:Name="HideAnnouncements" VerticalAlignment="Center" Content="启动时不再显示公告"
                          IsChecked="{Binding DoNotShowAnnouncement, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
                <Button x:Name="ShowAnnouncements" Content="查看公告" MinWidth="104" Height="32" HorizontalAlignment="Right"/>
              </Grid>
              <Grid Margin="4,0">
                <TextBlock VerticalAlignment="Center" Opacity=".67" Text="对话结束后，已提交的任务仍由 MAA 执行。"/>
                <Button x:Name="Website" Content="AA# 官网 ↗" ToolTip="https://aasharp.io/" HorizontalAlignment="Right" Padding="8,4" Background="Transparent" BorderThickness="0"/>
              </Grid>
            </StackPanel>
          </ScrollViewer>
        </UserControl>
        """;

    static object? Property(object obj,string name) => obj.GetType().GetProperty(name)?.GetValue(obj);
    static void SetProperty(object obj,string name,object value) =>
        obj.GetType().GetProperty(name)!.SetValue(obj,value);
    static object Element(string name) => hostPage!.GetType().GetMethod("FindName",[typeof(string)])!.Invoke(hostPage,[name])!;
    static void SetElement(string name,string property,object value) => SetProperty(Element(name),property,value);

    static bool AttachPage()
    {
        if (hostScreen!=null) return true;
        var app=Type.GetType("System.Windows.Application, PresentationFramework")?.GetProperty("Current")?.GetValue(null);
        if (app==null || Property(app,"MainWindow") is not object window || Property(window,"DataContext") is not object model
            || Property(model,"Items") is not IList items || items.Count<4) return false;
        if (items[3]?.GetType().Name!="SettingsViewModel") return false;
        if (items.Cast<object>().Any(item=>Property(item,"DisplayName") as string=="AA#")) return true;
        var stylet=AppDomain.CurrentDomain.GetAssemblies().Single(a=>a.GetName().Name=="Stylet");
        var screen=Activator.CreateInstance(stylet.GetType("Stylet.Screen",true)!)!;
        SetProperty(screen,"DisplayName","AA#");
        hostPage=Type.GetType("System.Windows.Markup.XamlReader, PresentationFramework",true)!
            .GetMethod("Parse",[typeof(string)])!.Invoke(null,[PageMarkup])!;
        SetProperty(hostPage,"DataContext",screen);
        stylet.GetType("Stylet.IViewAware",true)!.GetMethod("AttachView")!.Invoke(screen,[hostPage]);
        SetElement("Access","IsChecked",AllowMcp);
        SetElement("Version","Text","v"+BuildVersion.Split('+')[0]);
        foreach(var button in new[]{"Copy","Access","Stop","Verify","Setup","Website","ShowAnnouncements","RetryResources"})
        {
            object target=Element(button);
            var click=target.GetType().GetEvent("Click")!;
            click.AddEventHandler(target,Delegate.CreateDelegate(click.EventHandlerType!,
                typeof(Cli).GetMethod(nameof(PageClicked),BindingFlags.NonPublic|BindingFlags.Static)!));
        }
        items.Insert(4,screen);
        hostScreen=screen;
        WatchResources();
        BindAnnouncements();
        _=UpdatePage();
        return true;
    }

    static async Task UpdatePage()
    {
        while (!Environment.HasShutdownStarted)
        {
            try
            {
                await CheckGuideProgress();
                bool visible=(bool)await StartupHook.OnUi(()=>{
                    WatchResources();
                    BindAnnouncements();
                    return Property(hostPage!,"IsVisible") is true;
                });
                if (visible)
                {
                    var job=Current();
                    await StartupHook.OnUi(()=> { RenderPage(job); return true; });
                }
            }
            catch (Exception) { /* A closing WPF dispatcher no longer accepts UI work. */ }
            await Task.Delay(1000);
        }
    }
    static void RenderTimers()
    {
        try
        {
            var local=DateTime.Now;
            var plan=DescribeSchedule(Gui.ReadTimers(),local,"unchecked");
            if (plan["next"] is not Obj next)
            {
                SetElement("NextTimer","Text","还没有启用定时任务");
                SetElement("TimerNote","Text","可在 MAA 的「设置」中设定执行时间和唤醒方式。");
                return;
            }
            string When(string field)
            {
                var date=DateTime.ParseExact(Str(next,field),ClockFormat,CultureInfo.InvariantCulture);
                string day=date.Date==local.Date?"今天":date.Date>local.Date?"明天":"昨天";
                return day+date.ToString(" HH:mm",CultureInfo.InvariantCulture);
            }
            SetElement("NextTimer","Text",$"{When("start_at")}  ·  {Str(next,"profile")}  ·  已启用 {Int(plan,"enabled_count")} 项");
            var notes=new List<string> { Flag(plan,"wake_enabled") ? $"计划在{When("wake_at")} 唤醒" : "未开启定时唤醒，请保持 MAA 运行" };
            if (next["switch_at"]!=null) notes.Add($"计划在{When("switch_at")} 切换配置");
            if (plan["warnings"]!.AsArray().Any(w=>Str(w,"code") is "DUPLICATE_TIME" or "PROFILE_TIME_COLLISION"))
                notes.Add("时间可能冲突，请检查定时设置");
            if (Flag(plan,"forced")) notes.Add("强制定时可能中断当前任务");
            SetElement("TimerNote","Text",string.Join("。",notes)+"。");
        }
        catch
        {
            SetElement("NextTimer","Text","暂时无法读取定时设置");
            SetElement("TimerNote","Text","请在 MAA 的「设置」中查看。");
        }
    }
    static void RenderPage(Obj job)
    {
        var state=Str(job,"state");
        bool active=ActiveStates.Contains(state);
        bool nativeBusy=!active && Gui.HasNativeTask;
        string status=state switch {
            "queued" or "preparing"=>"正在准备","scanning" or "syncing"=>"正在核对账号",
            "switch"=>"正在切换账号","task" or "remaining" or "daily"=>"任务执行中",
            "completed"=>"上次任务已完成","failed"=>"上次任务失败，请在主页核对日志",
            "needs_attention"=>"需要确认上次执行结果","stopping"=>"正在停止","stopped"=>"已停止",_=>"空闲" };
        if (active && Int(job,"total")>0) status+=$"  ·  {Int(job,"index")} / {Int(job,"total")}";
        if (nativeBusy) status="MAA 正在执行任务，请在主页查看";
        SetElement("Progress","Text",status);
        RenderTimers();
        SetElement("Stop","IsEnabled",active && state!="stopping");
        SetElement("Health","Text",AllowMcp?"已在 MAA 中运行":"MCP 控制已关闭");
        SetElement("Verify","IsEnabled",!active && !nativeBusy && !SettingUp && !inspecting);
        SetElement("Setup","IsEnabled",!active && !nativeBusy && !SettingUp && !inspecting);
        Obj? setup;
        lock(OperationGate) setup=SetupStatus;
        SetElement("Setup","Content",Str(setup,"next_action")=="resume"?"继续准备":"准备环境");
        SetElement("Connection","Text",SettingUp?"正在准备，可切换到其他页面。":inspecting?"正在核对游戏画面…":
            Str(setup,"state")=="verified"?"已确认游戏主界面。":"检查当前设备和游戏画面。");
        SetElement("Message","Text",pageMessage!=""?pageMessage:Str(setup,"message"));
    }

    static async void PageClicked(object sender,EventArgs _)
    {
        try
        {
            var name=Property(sender,"Name") as string;
            pageMessage="";
            switch(name)
            {
                case "Access":
                    SaveAccess(Property(sender,"IsChecked") is true);
                    if (!AllowMcp) reviewTarget=null;
                    pageMessage=AllowMcp?"已允许本机助手控制 MAA。":"已关闭新的控制请求，重启后仍生效。正在执行的任务不受影响。";
                    break;
                case "Website":
                    using (Process.Start(new ProcessStartInfo("https://aasharp.io/"){UseShellExecute=true})) { }
                    break;
                case "ShowAnnouncements":
                    await Gui.ShowAnnouncements();
                    break;
                case "RetryResources":
                    WatchResources(retry:true);
                    break;
                case "Copy":
                    var config=new Obj { ["mcpServers"]=new Obj { ["maa-gui"]=new Obj { ["command"]=Self, ["args"]=new Arr("mcp") } } };
                    Type.GetType("System.Windows.Clipboard, PresentationCore",true)!.GetMethod("SetText",[typeof(string)])!
                        .Invoke(null,[Json(config)]);
                    pageMessage="已复制。在本机助手的 MCP 设置中导入即可。";
                    break;
                case "Stop":
                    pageMessage=Flag(await Task.Run(()=>Invoke("stop",new())),"ok")?"已请求停止。":"停止请求未确认，请在主页检查。";
                    break;
                case "Verify":
                    inspecting=true;
                    RenderPage(Current());
                    var result=await Task.Run(()=>Provision("verify",new(),connectForCheck:true));
                    pageMessage=Flag(result,"ok")?"已确认游戏主界面，截图和连接正常。":Str(result,"message","请检查游戏连接。");
                    break;
                case "Setup":
                    var box=Type.GetType("System.Windows.MessageBox, PresentationFramework",true)!;
                    var buttons=Type.GetType("System.Windows.MessageBoxButton, PresentationFramework",true)!;
                    if (box.GetMethod("Show",[typeof(string),typeof(string),buttons])!.Invoke(null,
                        ["检查并补齐模拟器和游戏，可能需要下载文件。不会执行日常。是否继续？","AA#",Enum.Parse(buttons,"OKCancel")])?.ToString()=="OK")
                        QueueSetup(new(){["resume"]=Str(SetupStatus,"next_action")=="resume"});
                    break;
            }
        }
        catch(Exception ex) { pageMessage="未能完成操作，请稍后再试。"; HostError("page",ex); }
        finally {
            if (ReferenceEquals(sender,Element("Verify"))) inspecting=false;
            try { RenderPage(Current()); } catch(Exception) { }
        }
    }
}
