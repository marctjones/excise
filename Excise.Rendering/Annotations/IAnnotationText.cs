using Excise.Annotations;
using Excise.Core.Document;
using SkiaSharp;

namespace Excise.Rendering.Annotations;

/// <summary>
/// What an annotation without an appearance needs from the page's renderer: a form runs as page content
/// does, a <c>/DA</c>
/// string is a piece of content stream, and the text it styles takes the renderer's fonts and state.
/// Every rectangle is in PDF space, Y up.
/// </summary>
internal interface IAnnotationText
{
    /// <summary>The face for text the file gives no font, or null when there is none.</summary>
    SKTypeface? PlainTypeface { get; }

    /// <summary>A comment's look, as an appearance the file brought would be drawn.</summary>
    void DrawForm(AnnotationLook look);

    /// <summary>A form field's value, centred in its height. What the field doesn't say, the form does.</summary>
    void DrawFieldValue(SKRect rect, string value, string? defaultAppearance, int? quadding);

    /// <summary>The rows of a list box from its first visible one down, the chosen ones reversed.</summary>
    void DrawListBox(SKRect rect, ListBoxRows rows);

    /// <summary>One line at the top of a FreeText box, in the annotation's own <c>/DA</c>.</summary>
    void DrawNoteLine(PdfAnnotation note, SKRect rect, string line);

    /// <summary>All of a FreeText's text, wrapped, for a script that needs shaping (#1363).</summary>
    void DrawShapedNote(PdfAnnotation note, SKRect rect, string contents);
}
