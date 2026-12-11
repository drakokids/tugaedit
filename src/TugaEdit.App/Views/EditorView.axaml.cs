using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>
/// Code editor for one tab. Colors, font and indentation come from the config files
/// (themes/*.json, languages.json, syntax/*.xshd) via <see cref="EditorConfigService"/>.
/// </summary>
public partial class EditorView : UserControl
{
    private readonly EditorConfigService _config = App.Services.GetRequiredService<EditorConfigService>();
    private EditorTabViewModel? _tab;

    public EditorView()
    {
        InitializeComponent();
        Editor.Options.HighlightCurrentLine = true;
        ActualThemeVariantChanged += (_, _) => ApplyStyle();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _config.Reloaded += OnConfigReloaded;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _config.Reloaded -= OnConfigReloaded;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;

        _tab = DataContext as EditorTabViewModel;
        if (_tab is null) return;

        _tab.PropertyChanged += OnTabPropertyChanged;
        Editor.Document = _tab.Document;
        ApplyStyle();
    }

    private void OnConfigReloaded(object? sender, EventArgs e) => ApplyStyle();

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Save As can change the extension (and so the language); Edit makes it writable.
        if (e.PropertyName is nameof(TabViewModel.FilePath) or nameof(TabViewModel.IsPreview))
            ApplyStyle();
    }

    private void ApplyStyle()
    {
        if (_tab is null) return;

        var style = _config.GetStyle(_tab.FilePath, ActualThemeVariant == ThemeVariant.Dark);

        Editor.SyntaxHighlighting = style.Highlighting;
        Editor.FontFamily = style.FontFamily;
        Editor.FontSize = style.FontSize;
        Editor.Background = style.Background;
        Editor.Foreground = style.Foreground;
        Editor.LineNumbersForeground = style.LineNumbers;
        Editor.WordWrap = style.WordWrap;
        Editor.Options.IndentationSize = style.TabSize;
        Editor.Options.ConvertTabsToSpaces = style.UseSpaces;
        Editor.TextArea.TextView.CurrentLineBackground = style.CurrentLine;
        Editor.TextArea.SelectionBrush = style.Selection;
        Editor.IsReadOnly = _tab.IsPreview;
    }
}
