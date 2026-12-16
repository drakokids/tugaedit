using Avalonia.Data.Converters;

namespace TugaEdit.App.ViewModels;

/// <summary>Small converters for the tree editor.</summary>
public static class TreeConverters
{
    /// <summary>value == parameter (string).</summary>
    public static readonly IValueConverter Is = new FuncValueConverter<string?, string?, bool>((value, parameter) => value == parameter);

    /// <summary>The tree is dimmed while the text has an error (it shows the last version that could be read).</summary>
    public static readonly IValueConverter ErrorOpacity = new FuncValueConverter<bool, double>(error => error ? 0.5 : 1.0);
}
