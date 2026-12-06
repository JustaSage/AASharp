#nullable enable
namespace System.Windows;
public class Application {
    public static Application? Current { get; private set; }
    public static void Initialize() => Current = new();
    public Application Dispatcher => this;
    public void InvokeAsync(Action fn) => fn();
}
