using Excise.Objects.Primitives;

namespace Excise.Content.Text;

/// <summary>
/// A content stream a page draws that is not a form XObject (a tiling pattern
/// cell, a soft-mask group, a Type3 glyph procedure) and that itself draws
/// text. Extraction does not make its glyphs page letters, so the page's glyph
/// pass can neither match nor remove them: a term redaction rewrites the
/// carrier's own stream, and what it cannot rewrite is reported.
/// </summary>
/// <param name="Stream">The carrier's own content stream.</param>
/// <param name="Kind">"tiling pattern", "soft-mask group" or "Type3 glyph procedure".</param>
/// <param name="Resources">What its names resolve through when it has no
/// <c>/Resources</c> of its own: a Type3 font's, else those in scope where it was drawn.</param>
/// <param name="Text">What it draws, in logical order; null when it could not be read.</param>
/// <param name="Unread">Why it could not be read, when <paramref name="Text"/> is null.</param>
/// <param name="Reach">#2065: a page-space rectangle the carrier's text cannot
/// fall outside, from where the page used it; null when no such bound could be
/// computed, which an area redaction must read as "anywhere on the page".</param>
internal sealed record NestedTextCarrier(
    PdfStream Stream, string Kind, PdfDictionary? Resources, string? Text, string? Unread = null,
    PdfRectangle? Reach = null);
