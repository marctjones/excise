using Excise.App.ViewModels;

namespace Excise.App.SingleView;

/// <summary>Print progress on the one-screen view.</summary>
internal sealed class SingleMainViewPrint
{
    private readonly SingleMainView _view;

    internal SingleMainViewPrint(SingleMainView view) => _view = view;

    internal void ShowPrintStatus(MainWindowViewModel viewModel) =>
        _view.PrintStatus.IsVisible = viewModel.Printing.IsPrinting && !string.IsNullOrEmpty(viewModel.OperationStatus);
}
