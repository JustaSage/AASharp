#nullable enable
namespace System.Windows;
public class Application {
    public static Application? Current { get; private set; }
    public static void Initialize() => Current = new();
    public Application Dispatcher => this;
    public Window MainWindow { get; } = new();
    public void InvokeAsync(Action fn) => fn();
}

public class Window {
    public event Action? Closed;
    public void Close() => Closed?.Invoke();
}
