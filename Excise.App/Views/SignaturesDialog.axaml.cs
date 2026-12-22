using Avalonia.Controls;
using Avalonia.Input;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Signatures window (#2587): the saved signature pictures, over <see cref="SignaturesDialogViewModel"/>.</summary>
internal partial class SignaturesDialog : Window
{
    public SignaturesDialog()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (DataContext is SignaturesDialogViewModel viewModel)
                viewModel.CloseRequested += (_, _) => Close();
        };
        // A name still being typed is saved when it loses focus, which closing does not cause.
        Closing += (_, _) => FocusManager?.Focus(null, NavigationMethod.Unspecified);
    }
}
