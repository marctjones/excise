using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Insert Pages" dialog (#2488): which source pages, and where they go. The caller reads
/// <see cref="InsertPagesDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class InsertPagesDialog : Window
{
    public InsertPagesDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is InsertPagesDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
