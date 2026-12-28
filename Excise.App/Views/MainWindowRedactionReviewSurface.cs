using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Excise.App.ViewModels;
using System;

namespace Excise.App.Views;

/// <summary>The redaction-review list on the window (#2568).</summary>
internal sealed class MainWindowRedactionReviewSurface
{
    private readonly MainWindow _window;

    internal MainWindowRedactionReviewSurface(MainWindow window) => _window = window;

    internal void OnRedactionReviewReady(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var list = _window.FindControl<ListBox>("RedactionReviewList");
            if (list == null || !list.IsEffectivelyVisible || list.SelectedIndex < 0)
                return;
            list.ScrollIntoView(list.SelectedIndex);
            list.UpdateLayout();
            list.ContainerFromIndex(list.SelectedIndex)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    internal void OnReviewedMatchTapped(object? sender, TappedEventArgs e)
    {
        if (_window.DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.RedactionReview.RevealSelected();
    }
}
