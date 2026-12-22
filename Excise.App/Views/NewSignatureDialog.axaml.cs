using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The New Signature window (#2587): Draw, Type and Import tabs over <see cref="NewSignatureDialogViewModel"/>.</summary>
internal partial class NewSignatureDialog : Window
{
    public NewSignatureDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is NewSignatureDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
    }
}
