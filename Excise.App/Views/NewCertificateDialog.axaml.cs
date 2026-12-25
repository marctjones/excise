using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The window over <see cref="NewCertificateDialogViewModel"/>.</summary>
internal partial class NewCertificateDialog : Window
{
    public NewCertificateDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is NewCertificateDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
        Opened += (_, _) => NewCertificateName.Focus();
        Closed += (_, _) => (DataContext as NewCertificateDialogViewModel)?.Closed();
    }
}
