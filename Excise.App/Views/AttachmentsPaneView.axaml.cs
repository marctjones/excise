using Avalonia.Controls;
using Avalonia.Input;

namespace Excise.App.Views;

/// <summary>The Attachments pane (#1563): the document's embedded files.</summary>
internal partial class AttachmentsPaneView : UserControl
{
    public AttachmentsPaneView() => InitializeComponent();

    /// <summary>
    /// Move keyboard focus into the list. The ListBox itself is not focusable; its rows are. Focus the
    /// selected row, else the first, so arrow keys work straight away. An empty pane has nothing to
    /// focus and is left alone.
    /// </summary>
    internal void FocusList()
    {
        if (!IsEffectivelyVisible || AttachmentsList.ItemCount == 0)
            return;
        // A pane shown for the first time has no rows until it is laid out.
        UpdateLayout();
        var index = AttachmentsList.SelectedIndex >= 0 ? AttachmentsList.SelectedIndex : 0;
        AttachmentsList.ScrollIntoView(index);
        AttachmentsList.UpdateLayout();
        AttachmentsList.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
    }
}
