using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Data.Sqlite;
using TugaEdit.App.ViewModels;
using TugaEdit.App.Views;
using TugaEdit.Core.Database;
using TugaEdit.Core.Projects;

namespace TugaEdit.App.Tests;

/// <summary>Phase 5 in the app: Database page, schema tree, query tabs, passwords.</summary>
public sealed class DatabaseAppTests
{
    private static async Task<(TestEnvironment Env, string Root, MainWindowViewModel Vm)> OpenShopAsync()
    {
        var env = new TestEnvironment();
        var root = env.CreateFolder("shop");
        DatabaseCoreTests.CreateShop(root);
        var vm = await env.CreateViewModelAsync();
        await vm.OpenFolderAsync(root);
        vm.SidebarMode = SidebarMode.Database;

        env.Dialogs.DbConnectionAnswer = editor =>
        {
            editor.Name = "local";
            editor.EngineIndex = (int)DbEngine.Sqlite;
            editor.File = "shop.db";
            return editor.Validate();
        };
        await vm.AddDbConnectionCommand.ExecuteAsync(null);
        await vm.ActiveProject.RunConfigLoading;
        return (env, root, vm);
    }

    private static async Task<DbNodeViewModel> ExpandAsync(DbNodeViewModel node)
    {
        node.IsExpanded = true;
        await node.Loading;
        return node;
    }

    [AvaloniaFact]
    public async Task A_connection_is_saved_without_password_and_its_tree_loads_when_expanded()
    {
        var (env, root, vm) = await OpenShopAsync();
        using var _ = env;

        var config = ProjectConfig.Load(root)!;
        Assert.Equal("shop.db", Assert.Single(config.Databases).File);
        var connection = Assert.Single(vm.DbConnections);
        Assert.True(vm.HasDbConnections);
        Assert.Equal("local", connection.Name);
        Assert.True(connection.Children.Single().IsMessage); // "Loading…" until expanded

        await ExpandAsync(connection);
        Assert.Equal(["customers", "orders", "big_orders"], connection.Children.Select(c => c.Name));
        var customers = await ExpandAsync(connection.Children[0]);
        Assert.Equal([DbNodeKind.Columns, DbNodeKind.Indexes], customers.Children.Select(c => c.Kind));
        var columns = await ExpandAsync(customers.Children[0]);
        Assert.Equal(["id", "name", "email"], columns.Children.Select(c => c.Name));
        var indexes = await ExpandAsync(customers.Children[1]);
        Assert.Equal("ix_customers_email", indexes.Children.Single().Name);

        // The same names twice are refused.
        env.Dialogs.DbConnectionAnswer = editor =>
        {
            editor.Name = "LOCAL";
            editor.EngineIndex = 0;
            editor.File = "x.db";
            Assert.False(editor.Validate());
            Assert.NotNull(editor.Error);
            return false;
        };
        await vm.AddDbConnectionCommand.ExecuteAsync(null);
        Assert.Single(vm.DbConnections);

        // A missing file shows the error in the tree (and can be retried).
        SqliteConnection.ClearAllPools(); // Windows cannot move a file SQLite still holds open
        File.Move(Path.Combine(root, "shop.db"), Path.Combine(root, "moved.db"));
        await connection.ReloadAsync();
        Assert.True(connection.Children.Single().IsError);
    }

    [AvaloniaFact]
    public async Task Tables_open_in_a_query_tab_and_queries_show_results_history_and_exports()
    {
        var (env, _, vm) = await OpenShopAsync();
        using var __ = env;
        var connection = await ExpandAsync(vm.DbConnections[0]);

        await vm.OpenDbTableCommand.ExecuteAsync(connection.Children.First(c => c.Name == "orders"));
        var tab = Assert.IsType<DbQueryTabViewModel>(vm.ActiveTab);
        await tab.Running;
        Assert.Equal("SELECT * FROM \"orders\" LIMIT 100;", tab.Sql);
        var result = Assert.Single(tab.Results);
        Assert.Equal(["id", "customer_id", "total", "paid"], result.Columns);
        Assert.Equal(3, result.Rows.Count);
        Assert.Equal("50.5", result.Rows[0][2]);
        Assert.Contains("3", tab.StatusMessage);

        // Selection runs only the selection; several results; history keeps both.
        tab.Sql = "SELECT name FROM customers;\nSELECT COUNT(*) FROM orders;";
        tab.SelectedSql = "SELECT name FROM customers;";
        await tab.RunCommand.ExecuteAsync(null);
        Assert.Equal(["Ana", "Rui, \"o Grande\"", "Zé"], Assert.Single(tab.Results).Rows.Select(r => r[0]));
        tab.SelectedSql = "";
        await tab.RunCommand.ExecuteAsync(null);
        Assert.Equal(2, tab.Results.Count);
        Assert.Equal(tab.Sql.Trim(), tab.History[0]);
        Assert.Equal("SELECT name FROM customers;", tab.History[1]);

        await tab.CopyCsvCommand.ExecuteAsync(tab.Results[0]);
        Assert.StartsWith("name\r\nAna\r\n", env.Dialogs.Clipboard);
        await tab.CopyJsonCommand.ExecuteAsync(tab.Results[0]);
        Assert.Contains("\"name\": \"Ana\"", env.Dialogs.Clipboard);

        // Row limit (shared setting).
        tab.MaxRows = 100;
        Assert.Equal(100, env.Settings.Current.DbMaxRows);

        // Errors are shown as the database wrote them.
        tab.Sql = "SELECT * FROM nope";
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Contains("no such table", tab.ErrorMessage);
        Assert.Empty(tab.Results);
    }

    [AvaloniaFact]
    public async Task Bulk_changes_ask_first_and_the_session_carries_on_between_runs()
    {
        var (env, root, vm) = await OpenShopAsync();
        using var _ = env;
        var tab = vm.OpenQueryTab(vm.ActiveProject.Config!.Databases[0], "DELETE FROM orders");

        env.Dialogs.ConfirmAnswer = false;
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Contains("DELETE", Assert.Single(env.Dialogs.Confirmations));
        tab.Sql = "SELECT COUNT(*) FROM orders";
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Equal("3", tab.Results[0].Rows[0][0]);

        // Same connection from run to run: a temporary table survives.
        tab.Sql = "CREATE TEMP TABLE scratch(x); INSERT INTO scratch VALUES (1), (2);";
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Contains("2", tab.StatusMessage);
        tab.Sql = "SELECT COUNT(*) FROM scratch";
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Equal("2", tab.Results[0].Rows[0][0]);

        env.Dialogs.ConfirmAnswer = true;
        tab.Sql = "UPDATE orders SET paid = 1";
        await tab.RunAllCommand.ExecuteAsync(null);
        Assert.Equal(2, env.Dialogs.Confirmations.Count);
        Assert.Contains("3", tab.StatusMessage);
        await vm.CloseTabCommand.ExecuteAsync(tab);
        Assert.DoesNotContain(tab, vm.Tabs);
    }

    [AvaloniaFact]
    public async Task Server_passwords_are_asked_once_and_kept_in_the_app_database_only()
    {
        var (env, root, vm) = await OpenShopAsync();
        using var _ = env;
        // Nothing listens on port 1: connecting fails fast, after the password question.
        var mysql = new DbConnectionInfo { Name = "mysql", Engine = DbEngine.MySql, Host = "127.0.0.1", Port = 1, User = "root" };

        env.Dialogs.PasswordAnswer = null; // cancelled: no connection, no error
        Assert.Null(await vm.OpenDbAsync(mysql, root));
        Assert.Equal(1, env.Dialogs.PasswordQuestions);

        env.Dialogs.PasswordAnswer = new Services.PasswordAnswer("s3cret", Remember: true);
        await Assert.ThrowsAnyAsync<Exception>(() => vm.OpenDbAsync(mysql, root));
        await Assert.ThrowsAnyAsync<Exception>(() => vm.OpenDbAsync(mysql, root));
        Assert.Equal(2, env.Dialogs.PasswordQuestions); // remembered

        // After a restart it is still known (app database), and never written to the project.
        var restarted = await env.RestartAsync();
        await restarted.OpenFolderAsync(root);
        await Assert.ThrowsAnyAsync<Exception>(() => restarted.OpenDbAsync(mysql, root));
        Assert.Equal(2, env.Dialogs.PasswordQuestions);
        Assert.DoesNotContain("s3cret", File.ReadAllText(ProjectConfig.PathFor(root)));
        Assert.DoesNotContain("s3cret", File.ReadAllText(ProjectConfig.ExamplePathFor(root)));
    }

    [AvaloniaFact]
    public async Task The_database_page_and_query_tab_render()
    {
        var (env, _, vm) = await OpenShopAsync();
        using var __ = env;
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var tree = window.FindControl<TreeView>("DbTree")!;
        Assert.True(tree.IsEffectivelyVisible);
        var connection = await ExpandAsync(vm.DbConnections[0]);
        await vm.OpenDbTableCommand.ExecuteAsync(connection.Children[0]);
        var tab = (DbQueryTabViewModel)vm.ActiveTab!;
        await tab.Running;
        Dispatcher.UIThread.RunJobs();

        var view = window.GetVisualDescendants().OfType<DbQueryView>().Single();
        var grid = view.FindControl<DataGrid>("ResultGrid")!;
        Assert.Equal(["id", "name", "email"], grid.Columns.Select(c => c.Header?.ToString()));
        Assert.Equal(3, ((System.Collections.IList)grid.ItemsSource!).Count);
        var editor = view.FindControl<AvaloniaEdit.TextEditor>("SqlEditor")!;
        Assert.Equal(tab.Sql, editor.Text);
        editor.Text = "SELECT 42 AS answer";
        Assert.Equal("SELECT 42 AS answer", tab.Sql);
        window.Close();
    }
}
