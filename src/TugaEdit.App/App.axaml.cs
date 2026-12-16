using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Localization;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core;
using TugaEdit.Core.Abstractions;
using TugaEdit.Core.Services;
using TugaEdit.Core.Settings;
using TugaEdit.Data;

namespace TugaEdit.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; internal set; } = default!; // tests set their own

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Services = ConfigureServices();

        // Default themes/languages/syntax files go to the user's config folder on first run.
        var seeded = AppPaths.SeedUserConfig();

        // Create / migrate the embedded DB and load preferences before the UI shows up.
        Services.GetRequiredService<SqliteDatabase>().InitializeAsync().GetAwaiter().GetResult();
        var settings = Services.GetRequiredService<SettingsService>();
        settings.LoadAsync().GetAwaiter().GetResult();
        Loc.Instance.Apply(settings.Current.Language, settings.Current.TugaMode);

        var editorConfig = Services.GetRequiredService<EditorConfigService>();
        editorConfig.Load();
        Services.GetRequiredService<FileTypeRegistry>()
            .Load(EditorConfigService.Resolve("file-types.json") ?? "", editorConfig.TextExtensions);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            Services.GetRequiredService<IDialogService>().Attach(window);
            var vm = Services.GetRequiredService<MainWindowViewModel>();
            window.DataContext = vm;
            if (seeded.BackedUp.Count > 0)
                vm.StatusText = Loc.Instance.Format("Status_ConfigBackedUp", string.Join(", ", seeded.BackedUp));
            else if (seeded.KeptEdited.Count > 0)
                vm.StatusText = Loc.Instance.Format("Status_ConfigKept", string.Join(", ", seeded.KeptEdited));
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => Services.GetRequiredService<WebPreviewServer>().Dispose();
            desktop.Exit += (_, _) =>
            {
                // shutdown/exit to every language server (briefly), then whatever is left is killed
                var lsp = Services.GetRequiredService<TugaEdit.Core.Lsp.LspManager>();
                Task.Run(lsp.StopAllAsync).Wait(TimeSpan.FromSeconds(2));
                lsp.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Data
        services.AddSingleton(_ => new SqliteDatabase(AppPaths.DatabasePath));
        services.AddSingleton<ISettingsRepository, SettingsRepository>();
        services.AddSingleton<IRecentFilesRepository, RecentFilesRepository>();
        services.AddSingleton<IFileHistoryRepository, FileHistoryRepository>();
        services.AddSingleton<IDbSecretsRepository, DbSecretsRepository>();
        services.AddSingleton<IApiStore, ApiStore>();
        services.AddSingleton<SettingsService>();

        // Editor / files
        services.AddSingleton<FileTypeRegistry>();
        services.AddSingleton<EditorConfigService>();
        services.AddSingleton<WebPreviewServer>();
        services.AddSingleton(_ => new TugaEdit.Core.Lsp.LspManager());

        // UI
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<MainWindowViewModel>();

        return services.BuildServiceProvider();
    }

    private static MainWindowViewModel MainViewModel => Services.GetRequiredService<MainWindowViewModel>();

    private void OnAboutClick(object? sender, EventArgs e) => MainViewModel.ShowAboutCommand.Execute(null);

    private void OnSettingsClick(object? sender, EventArgs e) => MainViewModel.OpenSettingsCommand.Execute(null);
}
