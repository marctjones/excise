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
        Opened += async (_, _) =>
        {
            if (DataContext is not SignWithCertificateDialogViewModel viewModel)
                return;
            FocusMissing(viewModel);
            await viewModel.Loading;
            if (SignChooseCertificateButton.IsFocused)
                FocusMissing(viewModel);
        };
        Closed += (_, _) => (DataContext as SignWithCertificateDialogViewModel)?.Closed();
    }

    private void FocusMissing(SignWithCertificateDialogViewModel viewModel)
    {
        Control missing = viewModel.NeedsPassword ? SignCertificatePassword
            : viewModel.HasCertificate ? SignCertificates
            : SignChooseCertificateButton;
        missing.Focus();
    }
}
