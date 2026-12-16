using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>A query tab: SQL editor (Mod+Enter runs the selection or everything) and the results grid.</summary>
public partial class DbQueryView : UserControl
{
    private DbQueryTabViewModel? _tab;
    private bool _updatingText;

    public DbQueryView()
    {
        InitializeComponent();
        SqlEditor.TextChanged += (_, _) =>
        {
            if (_updatingText || _tab is null) return;
            _tab.Sql = SqlEditor.Text;
        };
        SqlEditor.TextArea.SelectionChanged += (_, _) =>
        {
            if (_tab is not null) _tab.SelectedSql = SqlEditor.SelectedText;
        };
        SqlEditor.AddHandler(KeyDownEvent, OnEditorKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => ApplyStyle();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
        _tab = DataContext as DbQueryTabViewModel;
        if (_tab is null) return;
        _tab.PropertyChanged += OnTabPropertyChanged;
        SetEditorText(_tab.Sql);
        ApplyStyle();
        BuildGrid();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_tab is not null)
        {
            _tab.PropertyChanged -= OnTabPropertyChanged;
            _tab.PropertyChanged += OnTabPropertyChanged;
        }
        SqlEditor.Focus();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(DbQueryTabViewModel.Sql) when _tab is not null && SqlEditor.Text != _tab.Sql:
                SetEditorText(_tab.Sql);
                break;
            case nameof(DbQueryTabViewModel.SelectedResult):
                BuildGrid();
                break;
        }
    }

    private void SetEditorText(string text)
    {
        _updatingText = true;
        SqlEditor.Text = text;
        _updatingText = false;
    }

    private void ApplyStyle()
    {
        if (App.Services?.GetService<EditorConfigService>() is not { } config) return;
        var style = config.GetStyle("query.sql", ActualThemeVariant == ThemeVariant.Dark);
        SqlEditor.SyntaxHighlighting = style.Highlighting;
        SqlEditor.FontFamily = style.FontFamily;
        SqlEditor.FontSize = style.FontSize;
        SqlEditor.Background = style.Background;
        SqlEditor.Foreground = style.Foreground;
        SqlEditor.LineNumbersForeground = style.LineNumbers;
        ResultGrid.FontFamily = style.FontFamily;
    }

    /// <summary>One text column per result column; rows are arrays of display strings.</summary>
    private void BuildGrid()
    {
        ResultGrid.ItemsSource = null;
        ResultGrid.Columns.Clear();
        if (_tab?.SelectedResult is not { } result) return;
        for (var i = 0; i < result.Columns.Count; i++)
        {
            ResultGrid.Columns.Add(new DataGridTextColumn
            {
                Header = result.Columns[i].Replace("_", "__"), // no access keys
                Binding = new Binding($"[{i}]") { Mode = BindingMode.OneTime },
                MaxWidth = 480,
            });
        }
        ResultGrid.ItemsSource = result.Rows;
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+Enter (Cmd+Enter on macOS) runs.
        if (e.Key == Key.Enter && _tab is not null && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            e.Handled = true;
            if (_tab.RunCommand.CanExecute(null)) _tab.RunCommand.Execute(null);
        }
    }

    private void OnHistorySelected(object? sender, SelectionChangedEventArgs e)
    {
        if (_tab is null || HistoryList.SelectedItem is not string sql) return;
        _tab.UseHistoryCommand.Execute(sql);
        HistoryList.SelectedItem = null;
        HistoryButton.Flyout?.Hide();
        SqlEditor.Focus();
    }
}
