using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;

namespace TugaEdit.App.Localization;

/// <summary>
/// XAML: <c>Header="{l:T Menu_File}"</c>. Live-updates when the language changes.
/// <c>Plain=True</c> strips the access-key underscores (for native menus, titles, ...).
/// </summary>
public sealed class TExtension(string key) : MarkupExtension
{
    private static readonly IValueConverter StripAccessKeys =
        new FuncValueConverter<string?, string?>(s => s?.Replace("_", ""));

    public string Key { get; } = key;

    public bool Plain { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new ReflectionBinding($"[{Key}]")
        {
            Source = Loc.Instance,
            Mode = BindingMode.OneWay,
            Converter = Plain ? StripAccessKeys : null,
        };
}
