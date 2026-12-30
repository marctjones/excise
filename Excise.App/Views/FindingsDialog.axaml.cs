using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>Shows a <see cref="FindingsDialogViewModel"/>.</summary>
internal partial class FindingsDialog : Window
{
    public FindingsDialog()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, System.EventArgs e)
    {
        if (DataContext is not FindingsDialogViewModel viewModel)
            return;
        viewModel.CloseRequested += (_, _) => Close();
        // Escape closes a dialog that has only OK.
        FindingsActionButton.IsCancel = !viewModel.IsQuestion;
    }
}
