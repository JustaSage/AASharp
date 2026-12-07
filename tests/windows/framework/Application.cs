#nullable enable
using System.ComponentModel;
namespace System.Windows;
public class Application {
    public static Application? Current { get; private set; }
    public static void Initialize(string title="MAA mock",string tray="MaaAssistantArknights") {
        var app=new Application();
        app.MainWindow.DataContext.WindowTitle=title;
        app.MainWindow.Tray.Icon.Text=tray;
        Current=app;
    }
    public Application Dispatcher => this;
    public Window MainWindow { get; } = new();
    public void InvokeAsync(Action fn) => fn();
}

public class Window {
    public TitleModel DataContext { get; } = new();
    public string Title => DataContext.WindowTitle;
    public TrayControl Tray { get; } = new();
    public object? FindName(string name) => name=="NotifyIcon" ? Tray : null;
    public event Action? Closed;
    public void Close() => Closed?.Invoke();
}

public class TitleModel : INotifyPropertyChanged {
    public List<object> Items {get;}=new();
    public object? ActiveItem {get;set;}
    private string title="MAA mock";
    public event PropertyChangedEventHandler? PropertyChanged;
    public string WindowTitle {
        get => title;
        set {
            if (value==title) return;
            title=value;
            PropertyChanged?.Invoke(this,new(nameof(WindowTitle)));
        }
    }
}

public class TrayControl {
    public TrayIcon Icon { get; } = new();
    public object? FindName(string name) => name=="notifyIcon" ? Icon : null;
}
public class TrayIcon {
    public string Text { get; set; } = "MaaAssistantArknights";
}
