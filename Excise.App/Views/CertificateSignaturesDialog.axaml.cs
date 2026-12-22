using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Certificate Signatures window (#2558), over <see cref="CertificateSignaturesDialogViewModel"/>.</summary>
internal partial class CertificateSignaturesDialog : Window
{
    public CertificateSignaturesDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is CertificateSignaturesDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
    }
}
