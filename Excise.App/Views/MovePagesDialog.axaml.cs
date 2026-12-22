using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Move Pages" dialog (#2597): where the pages go. The caller reads
/// <see cref="MovePagesDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class MovePagesDialog : Window
{
    public MovePagesDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        // Type the page number at once: a number and Enter is the whole dialog.
        Opened += (_, _) => MovePagesNumberBox.Focus();
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is MovePagesDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
