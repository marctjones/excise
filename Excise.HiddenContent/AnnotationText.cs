using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>The entries of an annotation dictionary that hold its text. The one list (#2897).</summary>
internal static class AnnotationText
{
    /// <summary>The rich text form, XHTML that restates <c>/Contents</c> (§12.5.6.2, #1185): a string or a stream.</summary>
    internal const string RichText = "RC";

    /// <summary>The author of a comment (§12.5.6.2), but the name of the field on a form field.</summary>
    internal const string Author = "T";

    /// <summary>
    /// The comment itself (§12.5.2), its rich text, its subject, what a Redact annotation shows
    /// once it is applied (§12.5.6.23, #1427), and the author.
    /// </summary>
    internal static readonly IReadOnlyList<string> Keys = ["Contents", RichText, "Subj", "OverlayText", Author];

    /// <summary>
    /// <see cref="Keys"/> without the name of a form field, for a caller that must leave the field its
    /// name or that would report it as an author.
    /// </summary>
    internal static IEnumerable<string> KeysOf(PdfDocument document, PdfDictionary annotation) =>
        RedactionObjectGraph.IsFormObject(document, annotation) ? Keys.Where(key => key != Author) : Keys;
}
