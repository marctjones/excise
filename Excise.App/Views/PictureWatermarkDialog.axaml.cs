using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>
/// "Add Watermark" dialog (#2462). The caller reads
/// <see cref="PictureWatermarkDialogViewModel.Confirmed"/> after it closes.
/// </summary>
internal partial class PictureWatermarkDialog : Window
{
    public PictureWatermarkDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is PictureWatermarkDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
    }
}
