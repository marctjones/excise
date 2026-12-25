using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The window over <see cref="TrustCertificateDialogViewModel"/>.</summary>
internal partial class TrustCertificateDialog : Window
{
    public TrustCertificateDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is TrustCertificateDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
    }
}
