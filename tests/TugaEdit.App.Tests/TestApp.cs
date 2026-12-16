using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;
using TugaEdit.App.Tests;

[assembly: AvaloniaTestApplication(typeof(TestAppBuilder))]
// Loc is a process-wide singleton: tests that switch language must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace TugaEdit.App.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://TugaEdit.App.Tests"))
        {
            Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml"),
        });
        Styles.Add(new StyleInclude(new Uri("avares://TugaEdit.App.Tests"))
        {
            Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml"),
        });
    }
}

public static class TestAppBuilder
{
    static TestAppBuilder()
    {
        // Never read or write the developer's real settings/config (~/Library/..., %APPDATA%, ~/.config).
        Environment.SetEnvironmentVariable("TUGAEDIT_DATA_DIR",
            Directory.CreateTempSubdirectory("tugaedit-tests-data").FullName);
    }

    /// <summary>Folder for screenshots (TUGAEDIT_TEST_SCREENSHOTS): renders for real with Skia (slower).</summary>
    public static string? ScreenshotDir => Environment.GetEnvironmentVariable("TUGAEDIT_TEST_SCREENSHOTS");

    public static AppBuilder BuildAvaloniaApp() =>
        ScreenshotDir is null
            ? AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions())
            : AppBuilder.Configure<TestApp>().UseSkia().UseHarfBuzz().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
