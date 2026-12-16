using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Input;
using Avalonia.Media;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>History tab: refs on the left, commit graph, details and files of the selected commit.</summary>
public partial class GitHistoryView : UserControl
{
    public static readonly IValueConverter BoldIfTrue =
        new FuncValueConverter<bool, FontWeight>(b => b ? FontWeight.Bold : FontWeight.Normal);

    public GitHistoryView()
    {
        InitializeComponent();
    }

    private void OnRefDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: HistoryRefViewModel item }) item.Owner.SwitchToRefCommand.Execute(item);
    }

    private void OnFileTapped(object? sender, TappedEventArgs e)
    {
        if (sender is Control { DataContext: HistoryFileViewModel file }) file.Owner.OpenFileCommand.Execute(file);
    }
}
