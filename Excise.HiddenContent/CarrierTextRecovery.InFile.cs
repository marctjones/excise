using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Xfa;

namespace Excise.Core.Redaction;

public static partial class CarrierTextRecovery
{
    /// <summary>
    /// Every script (#2687): JavaScript of the document, its pages, annotations, fields and bookmarks, and the
    /// scripts of an XFA form. The other findings of the same scanners are left out.
    /// </summary>
    internal static IReadOnlyList<CarrierText> ScanScripts(PdfDocument doc, CancellationToken cancellationToken)
    {
        var index = IndexFields(doc);
        var actions = new List<CarrierText>();
        var inActions = new Collector(actions, cancellationToken, prefix: "", depth: 0);
        Guarded(inActions, "scripts", () => ScanActions(doc, inActions, index));
        var form = new List<CarrierText>();
        var inForm = new Collector(form, cancellationToken, prefix: "", depth: 0);
        Guarded(inForm, "XFA scripts", () => ScanXfa(doc, inForm));
        return [.. actions.Where(f => f.Carrier.StartsWith("JavaScript", StringComparison.Ordinal)),
            .. form.Where(f => f.Carrier == XfaScriptCarrier)];
    }

    private static InteractiveIndex IndexFields(PdfDocument doc)
    {
        var index = new InteractiveIndex();
        // A field above its boxes can hold a script no page leads to.
        var seen = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
        foreach (var field in doc.GetAcroForm()?.Fields ?? [])
            foreach (var node in FieldTree.SelfAndAbove(doc.Resolve, field.RawDictionary).TakeWhile(seen.Add))
                index.Fields.Add((node, node.ObjectNumber ?? 0, field.PageNumber ?? 0, field.FullName));
        return index;
    }

    /// <summary>
    /// The links, scripts and attached text files of <paramref name="doc"/> at their full length, to look for places where a
    /// word was cut out. Attached PDFs are not opened.
    /// </summary>
    internal static IReadOnlyList<CarrierText> ScanForBrokenText(PdfDocument doc, CancellationToken cancellationToken)
    {
        // Each part has its own limit, so that a book with thousands of links doesn't hide its attachments.
        return [.. Part("actions", c => ScanActions(doc, c, IndexFields(doc))), .. Part("XFA scripts", c => ScanXfa(doc, c)),
            .. Part("attachments", c => ScanAttachments(doc, c))];

        IEnumerable<CarrierText> Part(string name, Action<Collector> scan)
        {
            var found = new List<CarrierText>();
            var collector = new Collector(found, cancellationToken, prefix: "", depth: MaxAttachmentDepth) { Whole = true };
            Guarded(collector, name, () => scan(collector));
            return found.Where(f => f.Kind == CarrierFindingKind.Text);
        }
    }

    /// <summary>
    /// The document details a person wrote (<c>/Info</c> and the document's own XMP), without what software fills
    /// in. The XMP of single pictures is not a detail of the document.
    /// </summary>
    internal static IReadOnlyList<CarrierText> ScanDocumentDetails(PdfDocument doc, CancellationToken cancellationToken)
    {
        var found = new List<CarrierText>();
        var collector = new Collector(found, cancellationToken, prefix: "", depth: 0);
        Guarded(collector, "document details", () => ScanInfo(doc, collector));
        Guarded(collector, "XMP", () =>
        {
            if (doc.Catalog.ResolveStream(doc, "Metadata") is { } packet
                && SafeDecoded(packet) is { Length: > 0 } bytes
                && XfaXmlCarrier.TryLoadXml(bytes, out var xmp, out _) && xmp.Root is { } root)
                ReportXmpProperties(root, collector, packet.ObjectNumber ?? 0, "XMP");
        });
        return [.. found.Where(f => f.Kind == CarrierFindingKind.Text && !IsProductionDetail(f))];
    }

    // Swatches, printing plates, fonts, page sizes and review state, which design and TeX software writes. The
    // leftover checks after a redaction still read them; nobody looking for private details wants to.
    private static readonly string[] ProductionDetails =
    [
        "/Info /PTEX.", "/Info /GTS_", "/Info /Trapped", "XMP xmpG:", "XMP xmpGImg:", "XMP xmpTPg:", "XMP stDim:",
        "XMP stFnt:", "XMP adhocwf:", "XMP illustrator:", "XMP pdfd:", "XMP dc:language", "XMP dc:type", "XMP dc:format",
    ];

    private static bool IsProductionDetail(CarrierText detail) =>
        Array.Exists(ProductionDetails, start => detail.Carrier.StartsWith(start, StringComparison.Ordinal))
        || detail.Text.Equals("untitled", StringComparison.OrdinalIgnoreCase);
}
