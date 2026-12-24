using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using Excise.App.ViewModels;

namespace Excise.App.Views;

/// <summary>The Comments pane (#2372): the document's comments, to find, read and answer.</summary>
internal partial class CommentsPaneView : UserControl
{
    public CommentsPaneView() => InitializeComponent();

    /// <summary>A click on the comment already chosen goes back to it (#2372): the selection does not change, so the binding says nothing.</summary>
    private void OnCommentTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) != null)
            viewModel.CommentsPane.RevealSelected();
    }
}
