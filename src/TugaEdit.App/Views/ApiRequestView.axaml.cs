using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Microsoft.Extensions.DependencyInjection;
using TugaEdit.App.Services;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>An API request tab: body editor and response viewer (AvaloniaEdit, JSON colours); Mod+Enter sends.</summary>
public partial class ApiRequestView : UserControl
{
    private ApiRequestTabViewModel? _tab;
    private bool _updatingBody;

    public ApiRequestView()
    {
        InitializeComponent();
        BodyEditor.TextChanged += (_, _) =>
        {
            if (_updatingBody || _tab is null) return;
            _tab.Body = BodyEditor.Text;
        };
        UrlBox.LostFocus += (_, _) => _tab?.SplitUrlQuery();
        // Enter in the URL sends (like the Send button).
        UrlBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None || _tab is null) return;
            e.Handled = true;
            if (_tab.SendCommand.CanExecute(null)) _tab.SendCommand.Execute(null);
        };
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        ActualThemeVariantChanged += (_, _) => ApplyStyle();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
        _tab = DataContext as ApiRequestTabViewModel;
        if (_tab is null) return;
        _tab.PropertyChanged += OnTabPropertyChanged;
        SetBody(_tab.Body);
        ResponseEditor.Text = _tab.ResponseText;
        ApplyStyle();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_tab is null) return;
        _tab.PropertyChanged -= OnTabPropertyChanged;
        _tab.PropertyChanged += OnTabPropertyChanged;
        SetBody(_tab.Body);
        ResponseEditor.Text = _tab.ResponseText;
        if (_tab.Url.Length == 0) UrlBox.Focus();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_tab is not null) _tab.PropertyChanged -= OnTabPropertyChanged;
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_tab is null) return;
        switch (e.PropertyName)
        {
            case nameof(ApiRequestTabViewModel.Body) when BodyEditor.Text != _tab.Body:
                SetBody(_tab.Body);
                break;
            case nameof(ApiRequestTabViewModel.ResponseText):
                ResponseEditor.Text = _tab.ResponseText;
                ResponseEditor.ScrollToHome();
                break;
        }
    }

    private void SetBody(string text)
    {
        _updatingBody = true;
        BodyEditor.Text = text;
        _updatingBody = false;
    }

    private void ApplyStyle()
    {
        if (App.Services?.GetService<EditorConfigService>() is not { } config) return;
        var style = config.GetStyle("request.json", ActualThemeVariant == ThemeVariant.Dark);
        foreach (var editor in new[] { BodyEditor, ResponseEditor })
        {
            editor.SyntaxHighlighting = style.Highlighting;
            editor.FontFamily = style.FontFamily;
            editor.FontSize = style.FontSize;
            editor.Background = style.Background;
            editor.Foreground = style.Foreground;
            editor.LineNumbersForeground = style.LineNumbers;
        }
        PreviewText.FontFamily = style.FontFamily;
        SentText.FontFamily = style.FontFamily;
        UrlBox.FontFamily = style.FontFamily;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        // Ctrl+Enter (Cmd+Enter on macOS) sends.
        if (e.Key != Key.Enter || _tab is null || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0) return;
        e.Handled = true;
        if (_tab.SendCommand.CanExecute(null)) _tab.SendCommand.Execute(null);
    }
}
