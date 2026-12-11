using Avalonia;

namespace TugaEdit.App;

internal static class Program
{
    // Avalonia is not ready until AppMain is called: don't use Avalonia APIs before that.
    [STAThread]
    public static void Main(string[] args) =>
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);

    // Also used by the visual designer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
