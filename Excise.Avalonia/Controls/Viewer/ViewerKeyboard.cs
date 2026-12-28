using Avalonia.Controls;
using Avalonia.Input;

namespace Excise.Avalonia.Controls;

/// <summary>
/// Keyboard on the viewer: Tab through form fields, path drawing, page keys and zoom (#827, #2814).
/// </summary>
internal sealed class ViewerKeyboard
{
    private readonly PdfViewerControl _viewer;

    internal ViewerKeyboard(PdfViewerControl viewer) => _viewer = viewer;

    internal void OnKeyDown(object? sender, KeyEventArgs e)
    {
        _viewer._renderLoopWarmth.Touch();
        if (e.Key == Key.Tab && (e.KeyModifiers & ~KeyModifiers.Shift) == 0
            && _viewer.TabToAnotherPage(e.Source, backward: e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
        {
            e.Handled = true;
            return;
        }
        if (IsKeyboardEditingSource(e.Source))
            return;
        if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right && e.Source is Control { Tag: Excise.Core.Document.PdfField })
            return;

        if (_viewer.Pointer.Tool.HandlePathInProgressKey(e.Key) || _viewer.HandleAnnotationEscape(e.Key))
        {
            e.Handled = true;
            return;
        }

        bool handled = false;
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control) ||
                       e.KeyModifiers.HasFlag(KeyModifiers.Meta);

        if (control)
        {
            switch (e.Key)
            {
                case Key.Add:
                case Key.OemPlus:
                    _viewer.ZoomIn();
                    handled = true;
                    break;
                case Key.Subtract:
                case Key.OemMinus:
                    _viewer.ZoomOut();
                    handled = true;
                    break;
                case Key.D0:
                case Key.NumPad0:
                    _viewer.ZoomToActualSize();
                    handled = true;
                    break;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.PageDown:
                case Key.Right:
                case Key.Down:
                    _viewer.NextPage();
                    handled = true;
                    break;
                case Key.PageUp:
                case Key.Left:
                case Key.Up:
                    _viewer.PreviousPage();
                    handled = true;
                    break;
                case Key.Home:
                    if (_viewer.Document != null)
                    {
                        _viewer.CurrentPage = 1;
                        handled = true;
                    }
                    break;
                case Key.End:
                    if (_viewer.Document != null)
                    {
                        _viewer.CurrentPage = _viewer.Document.PageCount;
                        handled = true;
                    }
                    break;
                case Key.H:
                    handled = _viewer.MoveToNextStructure(
                        backward: e.KeyModifiers.HasFlag(KeyModifiers.Shift),
                        headingsOnly: true);
                    break;
            }
        }

        if (handled)
            e.Handled = true;
    }

    internal static bool IsKeyboardEditingSource(object? source) =>
        source is TextBox or ComboBox;
}
