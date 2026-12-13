// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;
using System.Reflection;

namespace AASharp;

internal static partial class Cli
{
    static object? hostPage;
    static object? hostScreen;
    // Parse only the embedded AA# template after MAA has initialized WPF.
    static string PageMarkup => ResourceText("AA.HostPage.xaml");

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
        SetElement("CopyMcpTest","ToolTip",AssistantCheckPrompt);
        SetElement("Version","Text","v"+BuildVersion.Split('+')[0]);
        foreach(var button in new[]{"Copy","CheckMcp","CopyMcpTest","Stop","Verify","Setup","Website","ShowAnnouncements","RetryResources",
            "Preview","PreviewRemaining","StartRemaining","StartProtected","DismissPreview","Today","TodayGame","TodayRange","TodayRefresh",
            "ClearProfiles","ReloadProfiles","TimerDetails","TimerHistory"})
        {
            object target=Element(button);
            var click=target.GetType().GetEvent("Click")!;
            click.AddEventHandler(target,Delegate.CreateDelegate(click.EventHandlerType!,
                typeof(Cli).GetMethod(nameof(PageClicked),BindingFlags.NonPublic|BindingFlags.Static)!));
        }
        BindPageChoices();
        var unloaded=hostPage.GetType().GetEvent("Unloaded")!;
        unloaded.AddEventHandler(hostPage,Delegate.CreateDelegate(unloaded.EventHandlerType!,
            typeof(Cli).GetMethod(nameof(PageUnloaded),BindingFlags.NonPublic|BindingFlags.Static)!));
        items.Insert(4,screen);
        hostScreen=screen;
        WatchResources();
        BindAnnouncements();
        _=UpdatePage();
        return true;
    }
}
