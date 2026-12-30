using Excise.Core.Primitives;
using Excise.Core.Redaction;

namespace Excise.Core.Document;

/// <summary>The signature dictionaries of a file, and what in them names the signer.</summary>
internal static class SignatureDictionaries
{
    /// <summary>§12.8.1 Table 255: the text strings of a signature dictionary that name or place its signer.</summary>
    internal static readonly string[] SignerKeys = { "Name", "Reason", "Location", "ContactInfo" };

    /// <summary>
    /// A signature or document time-stamp dictionary (§12.8.1, §12.8.5). <c>/Type</c>
    /// is optional there and UR3 signatures omit it, so <c>/ByteRange</c>, which
    /// nothing else has, identifies one too.
    /// </summary>
    internal static bool Is(PdfDocument document, PdfDictionary dict) =>
        dict.ResolveName(document, "Type") is "Sig" or "DocTimeStamp" || dict.GetOptional("ByteRange") != null;

    /// <summary>Every signature dictionary the object graph reaches.</summary>
    internal static List<PdfDictionary> All(PdfDocument document) =>
        RedactionObjectGraph.ReachableDictionaries(document).Where(dict => Is(document, dict)).ToList();

    /// <summary>
    /// The bytes of every certificate-bearing value of <paramref name="signatures"/>
    /// (<c>/Contents</c>, <c>/Cert</c>) and of the catalog's <c>/DSS</c>: each string
    /// and each decodable stream found by walking them.
    /// </summary>
    internal static IEnumerable<byte[]> CertificateData(PdfDocument document, IEnumerable<PdfDictionary> signatures)
    {
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<(PdfObject? Node, int Depth)>();
        stack.Push((document.Catalog.GetOptional("DSS"), 0));
        foreach (var sig in signatures)
        {
            stack.Push((sig.GetOptional("Contents"), 0));
            stack.Push((sig.GetOptional("Cert"), 0));
        }
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            if (node == null || depth > 32) continue;
            var value = RedactionObjectGraph.Resolve(document, node);
            if (!visited.Add(value)) continue;
            switch (value)
            {
                case PdfString s: yield return s.Bytes; break;
                case PdfStream stream:
                    yield return stream.IsFiltered && !stream.TryEnsureDecoded() ? stream.EncodedData : stream.DecodedData;
                    break;
                case PdfDictionary dict: foreach (var (_, v) in dict) stack.Push((v, depth + 1)); break;
                case PdfArray array: foreach (var v in array) stack.Push((v, depth + 1)); break;
            }
        }
    }
}
