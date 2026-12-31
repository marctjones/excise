using System.Text;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>Term-scrubs /Info strings and every reachable XMP packet.</summary>
internal static class InfoAndXmpCarrierScrubber
{
    internal static readonly string[] InfoKeys =
        { "Title", "Author", "Subject", "Keywords", "Creator", "Producer" };


    internal static bool ScrubInfo(PdfDocument document, CarrierScrub scrub)
    {
        var info = document.Info;
        if (info == null) return false;

        var changed = false;
        foreach (var key in InfoKeys)
        {
            var value = CarrierStringReader.ResolveStringOrNull(document, info, key);
            if (!scrub.TryApply(value, out var scrubbed)) continue;

            if (scrubbed.Length == 0)
                info.Remove(key);
            else
                info[key] = new PdfString(scrubbed);

            changed = true;
        }
        return changed;
    }

    internal static bool ScrubXmpMetadata(PdfDocument document, CarrierScrub scrub)
    {
        // #1129: EVERY reachable /Metadata packet, not just the catalog's.
        // §14.3.2 permits XMP on any object; a real CDC PDF kept the redacted
        // term in a page-level packet while the catalog packet scrubbed clean.
        var changed = false;
        foreach (var stream in document.EnumerateMetadataStreams())
        {
            if (stream.IsFiltered && !stream.TryEnsureDecoded())
            {
                scrub.Unexamined = "an XMP packet could not be decoded, so it was not examined and may still hold the term";   // #1863
                continue;
            }

            // The XMP packet is plain-text XML. We treat it as text rather than
            // parsing it: a redacted name can appear in dc:title, dc:description,
            // pdf:Keywords, or a custom schema we have never heard of, and a
            // text-level excision catches all of them.
            // A NUL means it is not UTF-8 text (UTF-16, or bytes of other objects), which this
            // search cannot read through.
            if (stream.DecodedData.AsSpan().Contains((byte)0))
                scrub.Unexamined = "an XMP packet is not UTF-8 text, so it was not fully examined and may still hold the term";
            var xmp = Encoding.UTF8.GetString(stream.DecodedData);
            // RemoveWhole empties the packet rather than cutting the term out of
            // it: an XMP packet is one value, and a shredded packet's surviving
            // schema is exactly the structure #1169 says can reveal the term.
            if (!scrub.TryApplyXml(xmp, out var scrubbed)) continue;

            // Write through the ENCODED bytes, not the decoded ones. The writer
            // serializes EncodedData; SetDecodedData only populates the decode
            // cache, so scrubbing that way would leave the secret in the saved
            // file while every in-memory read reported it gone.
            //
            // Storing the packet raw (dropping /Filter) is the conformant shape:
            // XMP must be readable without decompression anyway (§14.3.2).
            var bytes = Encoding.UTF8.GetBytes(scrubbed);
            stream.Remove("Filter");
            stream.Remove("DecodeParms");
            stream.SetEncodedData(bytes);
            stream["Length"] = new PdfInteger(bytes.Length);
            changed = true;
        }
        return changed;
    }
}
