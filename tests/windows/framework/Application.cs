namespace System.Windows;
public class Application {
    public static Application Current { get; } = new();
    public Application Dispatcher => this;
    public void InvokeAsync(Action fn) => fn();
}
