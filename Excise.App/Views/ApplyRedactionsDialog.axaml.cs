using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Apply Redactions" dialog (#2464): the matching and attachment choices for
/// one redacted copy. The caller reads
/// <see cref="ApplyRedactionsDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class ApplyRedactionsDialog : Window
{
    public ApplyRedactionsDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its
    // CloseRequested into closing the window, as ReduceFileSizeDialog does.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is ApplyRedactionsDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
