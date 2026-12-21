using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Split Document" dialog (#2487): how to split, and how many files that makes. The caller reads
/// <see cref="SplitDocumentDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class SplitDocumentDialog : Window
{
    public SplitDocumentDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is SplitDocumentDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
