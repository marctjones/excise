using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The window over <see cref="CertificatesDialogViewModel"/>.</summary>
internal partial class CertificatesDialog : Window
{
    public CertificatesDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CertificatesDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
    }
}
