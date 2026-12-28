using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Text;

namespace Excise.Avalonia.Controls;

/// <summary>A note over a form field takes the press from the field (#2524).</summary>
internal sealed class ViewerFormPointer
{
    private readonly PdfViewerControl _viewer;
    private readonly ViewerPointerInteraction _pointer;
    internal ViewerFormPointer(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _pointer = pointer;
    }



    /// <summary>
    /// True while the current press is on a sticky-note icon that sits over a form-field input
    /// (#2524). Set by <see cref="OnNoteOverFormFieldPressedTunnel"/>.
    /// </summary>
    internal bool PressIsNoteOverFormField => _pressIsNoteOverFormField;

    internal bool _pressIsNoteOverFormField;



    /// <summary>
    /// A note's icon drawn over a form field belongs to the note (#2524): the field's input is a
    /// control above the page, so without this the press focused the field and the note never
    /// opened. Runs on the tunnel pass, before the input sees the press, and takes the press from
    /// it; the bubble handler then stages the note's click or drag as for any other note.
    /// </summary>
    internal void OnNoteOverFormFieldPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        _pressIsNoteOverFormField = false;
        if (!e.GetCurrentPoint(_viewer).Properties.IsLeftButtonPressed || !IsFormFieldInputEvent(e))
            return;
        if (_pointer.HitTestStickyNoteForEvent(e, out _) == null)
            return;
        _pressIsNoteOverFormField = true;
        e.Handled = true;
    }



    /// <summary>Whether the event comes from a form field's input, in either view.</summary>
    internal static bool IsFormFieldInputEvent(RoutedEventArgs e)
    {
        for (var current = e.Source as StyledElement; current != null; current = current.Parent)
        {
            if (current is Control { Tag: PdfField })
                return true;
        }
        return false;
    }
}
