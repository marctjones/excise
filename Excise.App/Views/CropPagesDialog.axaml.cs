using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Crop Pages" dialog (#2375): which pages the dragged area applies to. The caller reads
/// <see cref="CropPagesDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class CropPagesDialog : Window
{
    public CropPagesDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    // Commands live in the view model (#1992); this only turns its CloseRequested into closing the window.
    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is CropPagesDialogViewModel viewModel)
            viewModel.CloseRequested += (_, _) => Close();
    }
}
