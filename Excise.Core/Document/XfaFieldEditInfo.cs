using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// #2030: what the form overlay shows about a field excise generated for a dynamic XFA form. A
/// non-empty <see cref="ReadOnlyReasons"/> means the field takes no value; <see cref="Hints"/> are the
/// form's declarative validation tests, shown and never enforced. Both hold document text (designer
/// messages): escape for display.
/// </summary>
/// <param name="InputRect">
/// #2275: where the field's input goes, in content-stream points: the widget box the form draws, without
/// its caption. The generated widget's <c>/Rect</c> is the whole field (its appearance redraws the
/// caption too), so an input sized from it covered the caption and, on a row-wide field, the row.
/// Null when the layout drew no widget box; the caller falls back to the field's rectangle.
/// </param>
/// <param name="Label">What the form calls the field: its caption, else its tooltip; null when it has neither.</param>
internal sealed record XfaFieldEditInfo(IReadOnlyList<string> ReadOnlyReasons, IReadOnlyList<string> Hints, PdfRectangle? InputRect = null, string? Label = null)
{
    public bool Editable => ReadOnlyReasons.Count == 0;
}
