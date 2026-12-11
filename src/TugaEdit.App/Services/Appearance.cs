using Avalonia;

namespace TugaEdit.App.Services;

/// <summary>
/// Application-wide UI font size. Every window and the app's own XAML use the resources set here
/// (UiFontSize, UiFontSizeSmall, UiFontSizeTiny, UiFontSizeLarge), and the Fluent theme's own
/// size resources are overridden so buttons, menus, text boxes and tooltips follow too.
/// </summary>
public static class Appearance
{
    public static void ApplyUiFontSize(Application app, double size)
    {
        var r = app.Resources;
        r["UiFontSize"] = size;
        r["UiFontSizeSmall"] = size - 1;
        r["UiFontSizeTiny"] = Math.Max(size - 3, 7);
        r["UiFontSizeLarge"] = size + 2;

        // Fluent theme keys
        r["ControlContentThemeFontSize"] = size;
        r["ToolTipContentThemeFontSize"] = Math.Max(size - 2, 7);
    }
}
