using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.Core.Safety;

/// <summary>
/// Takes the scripts and requests for outside files out of an XFA form. A static form works without its XFA part, as
/// an ordinary form, so all of that goes. A dynamic one has nothing else to show, so its XML stays without them.
/// </summary>
internal static partial class XfaCleaner
{
    /// <summary>How many scripts were removed.</summary>
    public static int Run(PdfDocument document, CancellationToken cancellationToken)
    {
        var xfa = document.ResolveUndecoded(document.Catalog.ResolveDictionary(document, "AcroForm")?.GetOptional("XFA") ?? PdfNull.Instance);
        var parts = xfa is PdfArray array ? array.Select(document.ResolveUndecoded).OfType<PdfStream>().ToList()
            : xfa is PdfStream one ? [one] : [];
        if (parts.Count == 0)
            return 0;

        var isDynamic = document.DetectXfaForm() == PdfXfaFormKind.Dynamic;
        var scripts = 0;
        foreach (var part in parts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Latin-1 keeps every byte, and the tags are ASCII in every encoding XFA uses but UTF-16.
            var text = Encoding.Latin1.GetString(part.DecodedDataOrEmpty);
            scripts += ScriptElement().Count(text);
            if (!isDynamic)
                continue;
            var cleaned = ScriptElement().Replace(text, "");
            if (OutsideReferences.Remove(cleaned) is { } withoutReferences)
                cleaned = withoutReferences;
            if (cleaned != text)
                part.DecodedData = Encoding.Latin1.GetBytes(cleaned);
        }
        if (!isDynamic)
            document.RemoveXfaForm();
        return scripts;
    }

    [GeneratedRegex(@"<(?<tag>(?:[\w.-]+:)?script)\b[^>]*(?:/>|>.*?</\k<tag>\s*>)", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex ScriptElement();
}

/// <summary>A document type declaration in form data, which only serves to define names for other text or files.</summary>
internal static partial class OutsideReferences
{
    /// <summary><paramref name="xml"/> without its declaration and the names it defines; null when it has none.</summary>
    public static string? Remove(string xml)
    {
        if (Declaration().Match(xml) is not { Success: true } declaration)
            return null;
        // Without the declaration these names would make the XML unreadable.
        return NamedText().Replace(xml.Remove(declaration.Index, declaration.Length), "");
    }

    [GeneratedRegex(@"<!DOCTYPE\b[^\[>]*(\[.*?\]\s*)?>", RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"&(?!(?:amp|lt|gt|quot|apos|#\w+);)[\w.:-]+;", RegexOptions.CultureInvariant)]
    private static partial Regex NamedText();
}
