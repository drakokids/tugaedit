using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;

namespace TugaEdit.App.Tests;

public sealed class PresentationTests
{
    [AvaloniaFact]
    public async Task Preview_opens_full_screen_follows_the_editor_and_Esc_closes_it()
    {
        using var env = new TestEnvironment();
        var md = env.CreateFile("diagram.md", "# Fluxo\n\n```mermaid\ngraph TD\n A --> B\n```\n");
        var other = env.CreateFile("other.md", "# Outro");
        var vm = await env.CreateViewModelAsync();
        var window = new MainWindow { DataContext = vm };
        window.Show();
        vm.ToggleWebPreviewCommand.Execute(null);
        await vm.OpenPathAsync(md);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.HasWebPreview);

        var button = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FullScreenPreviewButton");
        Assert.True(button.IsEnabled);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        var presentation = Assert.IsType<PresentationWindow>(window.Presentation);
        Assert.True(presentation.IsVisible);
        Assert.Equal(WindowState.FullScreen, presentation.WindowState);

        // Switching file in the editor: the full-screen view follows.
        var web = presentation.GetVisualDescendants().OfType<NativeWebView>().Single();
        await vm.OpenPathAsync(other);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("other.md", vm.WebPreviewUri!.ToString());

        presentation.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
        Dispatcher.UIThread.RunJobs();
        Assert.False(presentation.IsVisible);
        Assert.Null(window.Presentation);
        Assert.NotNull(web);
        window.Close();
    }
}
