using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Sign with Certificate window (#2557), over <see cref="SignWithCertificateDialogViewModel"/>.</summary>
internal partial class SignWithCertificateDialog : Window
{
    public SignWithCertificateDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SignWithCertificateDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
        // What is still missing gets the focus.
        Opened += (_, _) =>
        {
            Control missing = DataContext is SignWithCertificateDialogViewModel { HasCertificate: true }
                ? SignCertificatePassword
                : SignChooseCertificateButton;
            missing.Focus();
        };
        Closed += (_, _) => (DataContext as SignWithCertificateDialogViewModel)?.Closed();
    }
}
