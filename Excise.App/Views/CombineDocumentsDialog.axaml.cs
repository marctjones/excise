using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Combine Documents" dialog (#2489): the files to combine, in order. The caller reads
/// <see cref="CombineDocumentsDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class CombineDocumentsDialog : Window
{
    public CombineDocumentsDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is CombineDocumentsDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
