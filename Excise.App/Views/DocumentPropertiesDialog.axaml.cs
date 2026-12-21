using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Document Properties" dialog (#2498). The caller reads
/// <see cref="DocumentPropertiesDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class DocumentPropertiesDialog : Window
{
    public DocumentPropertiesDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is DocumentPropertiesDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
