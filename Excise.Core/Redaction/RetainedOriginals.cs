using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// #2656: a redaction edits a page's own copy of a picture or form, and detaches the XFA packets. When
/// something else in the file still uses the original, the original is saved with it. That is not redacted
/// here, because it can be on a page the user did not mark: it is reported.
/// </summary>
internal static class RetainedOriginals
{
    /// <summary>The streams of the XFA form, read before a redaction removes it.</summary>
    internal static List<PdfStream> XfaPackets(PdfDocument document)
    {
        if (document.Catalog.ResolveDictionary(document, "AcroForm") is not { } form
            || form.GetOptional("XFA") is not { } xfa) return [];
        return document.Resolve(xfa) switch
        {
            PdfStream packet => [packet],
            PdfArray parts => parts.Select(document.Resolve).OfType<PdfStream>().ToList(),
            _ => [],
        };
    }

    /// <summary>One refused row for each kind and set of pages among the <paramref name="originals"/> the file still reaches.</summary>
    internal static List<CarrierResult> Report(PdfDocument document, IEnumerable<PdfStream>? originals)
    {
        var streams = new HashSet<PdfStream>(originals ?? [], ReferenceEqualityComparer.Instance);
        var rows = new List<CarrierResult>();
        if (streams.Count == 0) return rows;
        var reachable = document.ComputeReachableObjects();
        streams.RemoveWhere(s => s.ObjectNumber is not { } n || !reachable.Contains(n));
        if (streams.Count == 0) return rows;

        var pagesOf = streams.ToDictionary<PdfStream, PdfStream, SortedSet<int>>(s => s, _ => [], ReferenceEqualityComparer.Instance);
        for (var number = 1; number <= document.PageCount; number++)
            foreach (var (_, value) in document.GetPage(number).Resources?.ResolveDictionary(document, "XObject") ?? new PdfDictionary())
                if (document.Resolve(value) is PdfStream drawn && pagesOf.TryGetValue(drawn, out var pages))
                    pages.Add(number);

        foreach (var (stream, pages) in pagesOf.OrderBy(p => p.Value.Count > 0 ? p.Value.Min : int.MaxValue))
        {
            var kind = stream.ResolveName(document, "Subtype") switch
            {
                _ when stream.ContainsKey("PatternType") => "pattern",
                _ when stream.ContainsKey("ShadingType") => "shading",
                "Image" => "image XObject", "Form" => "form XObject", _ => "XFA form packet",
            };
            var row = new CarrierResult(
                pages.Count > 0 ? $"{kind} still drawn on page(s) {string.Join(", ", pages)}" : $"{kind} still used elsewhere in the file",
                false,
                kind switch
                {
                    "image XObject" => "an image this redaction region-edited or removed is shared, and the original, including the "
                        + "redacted area's pixels, is still in the saved file",
                    "pattern" or "shading" => "a drawing this redaction removed was painted with it, and it is still in the saved file",
                    "form XObject" => "a form this redaction removed text, images or drawings from is shared, and the original is still in the saved file",
                    _ => "the XFA form was removed, but something else in the file still points to this part of it, which restates form values",
                } + (pages.Count > 0 ? "; redact those pages too (#1493)" : ""));
            if (!rows.Contains(row)) rows.Add(row);
        }
        return rows;
    }
}
