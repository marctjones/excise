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

/// <summary>The viewer cursor for links, notes and text.</summary>
internal sealed class ViewerHoverCursor
{
    private readonly PdfViewerControl _viewer;
    internal ViewerHoverCursor(PdfViewerControl viewer, ViewerPointerInteraction pointer)
    {
        _viewer = viewer;
        _ = pointer;
    }



    /// <summary>
    /// Cursor + <see cref="LinkHovered"/> feedback for whatever link (if any)
    /// is currently under the pointer (#625). Reference-compares against the
    /// last hover target so this is a no-op while the pointer sits still or
    /// moves within the same link's rect, and only fires on genuine enter/exit.
    /// </summary>
    // Cursor instances are created LAZILY on first use, never in a static/field
    // initializer: constructing a Cursor needs Avalonia's platform cursor
    // factory, which does not exist at type-initialization time (#831 — a static
    // readonly here crashed PdfViewerControl's static ctor under the test host).
    internal Cursor? _ibeamCursor;


    internal Cursor? _handCursor;


    internal Cursor IbeamCursor => _ibeamCursor ??= new Cursor(StandardCursorType.Ibeam);


    internal Cursor HandCursor => _handCursor ??= new Cursor(StandardCursorType.Hand);



    /// <summary>
    /// Cursor reflects the affordance under the pointer on EVERY move: Hand
    /// over a link or a sticky note (#1797 — hovering a note gave no visual
    /// hint it was clickable), I-beam when text selection is active (#831),
    /// else the default arrow. Called every move regardless of whether the
    /// hover target CHANGED — <see cref="_pointer.UpdateAnnotationHoverState"/>'s own
    /// change-gate exists for firing its STATUS event once, not for the
    /// cursor, which must keep reasserting Hand while the pointer sits still
    /// over an unchanging note. Cursor instances are cached; setting the same
    /// value is a no-op in Avalonia.
    /// </summary>
    internal void UpdateHoverCursor(PdfLink? link, PdfAnnotation? annotation, bool overText = false, bool overSelection = false)
    {
        _viewer.Cursor = link != null || annotation?.Subtype == PdfAnnotationSubtype.Text
            ? HandCursor
            : !overSelection && (_viewer.InteractionMode == InteractionMode.TextSelection || overText)
                ? IbeamCursor
                : Cursor.Default;
    }
}
