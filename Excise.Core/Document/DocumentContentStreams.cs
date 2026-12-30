using Excise.Core.Content;
using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Document;

/// <summary>Every content stream of a document, for code that reads or rewrites them all.</summary>
internal static class DocumentContentStreams
{
    /// <summary>
    /// Give every content stream in the document to <paramref name="edit"/> and
    /// write back each one it returns a stream for (null: unchanged): each
    /// page's content, and every form XObject, tiling pattern, Type 3 glyph and
    /// appearance stream reachable from the object graph. A stream whose bytes
    /// <paramref name="mayHold"/> rules out is not parsed. Each stream is parsed
    /// without operator metadata. <paramref name="unreadable"/> counts the
    /// streams that could not be read. Shared by the term stages that read
    /// content streams (#1854, #2256), so they examine the same streams.
    ///
    /// <para>Each stream is first parsed WITHOUT source spans and given to
    /// <paramref name="edit"/>; most streams hold no term, so the edit returns
    /// null and nothing is written. Recording spans hashes every operator
    /// (SHA-256, the #1093 guard): on a 6-page form about 13% of the redaction's
    /// time went to streams this method never wrote back (#2075). Only a stream the edit
    /// changes is parsed again WITH spans and edited again, and that second
    /// result is written, so every operator the edit leaves alone is still
    /// copied verbatim. The two parses read the same bytes and differ only in
    /// the spans, which no edit reads; an edit changes only the operands of the
    /// parse it is given and <c>CarrierScrub.TryApply</c>'s found flag, so the
    /// second run sees what the first saw and decides the same. The page
    /// hidden-layer pass does the same (<c>RedactionFeatureStripper</c>).</para>
    /// </summary>
    internal static bool Rewrite(
        PdfDocument document, Func<byte[], bool>? mayHold,
        Func<ContentStream, ContentStream?> edit, out int unreadable)
    {
        var changed = false;
        var streams = new HashSet<PdfStream>(ReferenceEqualityComparer.Instance);
        foreach (var dict in RedactionObjectGraph.ReachableDictionaries(document))
        {
            if (dict is PdfStream stream
                && (stream.ResolveName(document, "Subtype") == "Form" || stream.ResolveInt(document, "PatternType", 0) == 1))
                streams.Add(stream);
            // Type 3 glyphs, and appearance streams whether or not they declare /Subtype /Form.
            foreach (var key in new[] { "CharProcs", "AP" })
                if (dict.ResolveDictionary(document, key) is { } procs)
                    foreach (var (_, value) in procs)
                        switch (document.Resolve(value))
                        {
                            case PdfStream s: streams.Add(s); break;
                            case PdfDictionary states:
                                foreach (var (_, state) in states)
                                    if (document.Resolve(state) is PdfStream a) streams.Add(a);
                                break;
                        }
        }

        unreadable = 0;
        for (var p = 1; p <= document.PageCount; p++)
        {
            try
            {
                var page = document.GetPage(p);   // a page tree that cannot be walked is an unreadable page
                if (mayHold != null && !mayHold(page.GetContentStreamBytes())) continue;
                if (edit(page.GetContentStream(trackSourceSpans: false, computeOperatorMetadata: false)) is null) continue;
                var content = page.GetContentStream(trackSourceSpans: true, computeOperatorMetadata: false);
                if (edit(content) is not { } edited) continue;
                page.SetContentStream(edited);
                changed = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unreadable++; }
        }

        foreach (var stream in streams)
        {
            try
            {
                if (stream.IsFiltered && !stream.TryEnsureDecoded()) { unreadable++; continue; }
                var bytes = stream.DecodedData;
                if (mayHold != null && !mayHold(bytes)) continue;
                if (edit(new ContentStreamParser(bytes) { ComputeOperatorMetadata = false }.Parse()) is null) continue;
                var content = new ContentStreamParser(bytes)
                {
                    TrackSourceSpans = true,
                    ComputeOperatorMetadata = false,
                }.Parse();
                if (edit(content) is not { } edited) continue;
                stream.DecodedData = new ContentStreamWriter().Write(edited, bytes);
                changed = true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { unreadable++; }
        }
        return changed;
    }
}
