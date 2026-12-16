using Avalonia;
using Avalonia.Controls;

namespace TugaEdit.App.Views;

/// <summary>The bar at the top of the .res / .icns editors.</summary>
public partial class ResourceBar : UserControl
{
    public static readonly StyledProperty<string?> SummaryProperty = AvaloniaProperty.Register<ResourceBar, string?>(nameof(Summary));

    public ResourceBar() => InitializeComponent();

    /// <summary>Short description next to the kind (number of resources, sizes...).</summary>
    public string? Summary
    {
        get => GetValue(SummaryProperty);
        set => SetValue(SummaryProperty, value);
    }
}
