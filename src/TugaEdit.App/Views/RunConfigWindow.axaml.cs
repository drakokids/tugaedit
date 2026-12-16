using Avalonia.Controls;
using TugaEdit.App.ViewModels;

namespace TugaEdit.App.Views;

/// <summary>Run > Configure: build/run profiles of the project (closes with true when saved).</summary>
public partial class RunConfigWindow : Window
{
    public RunConfigWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is RunConfigViewModel vm) vm.Close = result => Close(result);
    }
}
