// SPDX-License-Identifier: AGPL-3.0-only
using System.Collections;

internal static partial class Gui
{
    internal static object AnnouncementModel=>Get(T("Helper.Instances"),"AnnouncementDialogViewModel");
    internal static Task ShowAnnouncements()=>
        (Task)Call(Get(T("Helper.Instances"),"SettingsViewModel"),"CheckAndDownloadAnnouncement")!;
    internal static string AnnouncementLanguage
    {
        get
        {
            try { return (string)Get(Get(T("ViewModels.UI.SettingsViewModel"),"GuiSettings"),"Language"); }
            catch { return CultureInfo.CurrentUICulture.Name; }
        }
    }
}

namespace AASharp
{
    internal static partial class Cli
    {
        // MAA already persists DoNotShow across Profile changes. Its separate
        // DoNotShowAgain flag is reset when the announcement content changes.
        const string AnnouncementCheck="""
            <CheckBox xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                      Name="AASharpHideAnnouncements" Height="30" Margin="6,0,10,0"
                      HorizontalAlignment="Center" VerticalContentAlignment="Center"
                      IsChecked="{Binding DoNotShowAnnouncement, Mode=TwoWay, UpdateSourceTrigger=PropertyChanged}"/>
            """;
        static WeakReference<object>? boundAnnouncement;
        static bool announcementReady,announcementError;

        // Only touch the known WPF announcement dialog after its model is ready.
        // Never match window titles or change the agreement, update or guide UI.
        static void BindAnnouncements()
        {
            try
            {
                object model=Gui.AnnouncementModel;
                if (model.GetType().FullName!="MaaWpfGui.ViewModels.Dialogs.AnnouncementDialogViewModel" ||
                    Property(model,"DoNotShowAnnouncement") is not bool) return;
                bool chinese=Gui.AnnouncementLanguage.StartsWith("zh",StringComparison.OrdinalIgnoreCase);
                if (!announcementReady)
                {
                    var group=Element("Announcements");
                    SetProperty(group,"DataContext",model);
                    if (!chinese)
                    {
                        SetElement("HideAnnouncements","Content","Hide announcements on startup");
                        SetElement("ShowAnnouncements","Content","View announcements");
                    }
                    SetProperty(group,"Visibility",Enum.Parse(Property(group,"Visibility")!.GetType(),"Visible"));
                    announcementReady=true;
                }
                if (Property(model,"View") is not object view || Property(view,"IsLoaded") is not true ||
                    view.GetType().FullName!="MaaWpfGui.Views.Dialogs.AnnouncementDialogView" ||
                    !ReferenceEquals(Property(view,"DataContext"),model)) return;
                if (boundAnnouncement!=null && boundAnnouncement.TryGetTarget(out var last) && ReferenceEquals(last,view)) return;

                // In v6.23.3 the right-hand grid contains exactly one action row.
                var content=Property(view,"Content");
                if (content==null || Property(content,"Children") is not IList columns || columns.Count!=2 ||
                    Property(columns[1]!,"Children") is not IList right) return;
                foreach (object panel in right)
                {
                    if (panel.GetType().Name!="StackPanel" || Property(panel,"Children") is not IList { Count:2 } items
                        || items[0]?.GetType().Name!="CheckBox" || items[1]?.GetType().Name!="Button") continue;
                    var check=Type.GetType("System.Windows.Markup.XamlReader, PresentationFramework",true)!
                        .GetMethod("Parse",[typeof(string)])!.Invoke(null,[AnnouncementCheck])!;
                    SetProperty(check,"Content",chinese?"不再显示":"Don't show again");
                    SetProperty(check,"ToolTip",chinese?"以后启动 MAA 时不再弹出公告，包括新公告。可在 AA# 页面恢复。":
                        "Hide all future announcements on startup. You can change this on the AA# tab.");
                    items.Insert(1,check);
                    boundAnnouncement=new(view);
                    break;
                }
            }
            catch (Exception e)
            {
                if (!announcementError) HostError("announcements",e);
                announcementError=true;
            }
        }
    }
}
