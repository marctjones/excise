using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Interchange;

/// <summary>The names (<c>/NM</c>, ISO 32000-2 Table 166) that tell a page's comments apart in a data file.</summary>
internal static class CommentNames
{
    internal static string New() => $"excise-{Guid.NewGuid():N}";

    /// <summary>
    /// The comment's name or, when the PDF gives it none, one made from what it says and where, so that
    /// a comment exported and imported again is known to be the same.
    /// </summary>
    internal static string Of(PdfDocument document, PdfAnnotation annotation, int pageNumber)
    {
        if (!string.IsNullOrEmpty(annotation.Name))
            return annotation.Name;
        var raw = annotation.RawDictionary;
        var r = annotation.Rect.Normalize();
        var text = string.Join('\n',
            string.Create(CultureInfo.InvariantCulture, $"{pageNumber} {r.Left:F2} {r.Bottom:F2} {r.Right:F2} {r.Top:F2}"),
            raw.ResolveName(document, "Subtype"), annotation.Author, raw.ResolveString(document, "CreationDate"), raw.ResolveString(document, "M"),
            raw.ResolveString(document, "State"), annotation.Contents);
        return "excise-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)).AsSpan(0, 16));
    }
}
