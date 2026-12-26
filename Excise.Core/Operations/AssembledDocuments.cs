using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Operations;

/// <summary>
/// Attachments and claims of a file made by Combine, Extract or Split (#2755, #2756).
/// </summary>
internal static class AssembledDocuments
{
    /// <summary>Document-level attachments, not those that belong to a page annotation.</summary>
    internal static IReadOnlyList<string> DocumentAttachmentNames(PdfDocument document) =>
        document.GetEmbeddedFiles()
            .Where(file => file.PageNumber == null)
            .Select(file => file.FileName ?? file.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>Keep every source's document attachments. A repeated name gets (2), (3).</summary>
    internal static void CopyDocumentAttachments(PdfDocument target, IEnumerable<PdfDocument> sources)
    {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources)
        {
            foreach (var file in source.GetEmbeddedFiles().Where(f => f.PageNumber == null))
            {
                var name = file.FileName ?? file.Name;
                if (file.Bytes == null || string.IsNullOrWhiteSpace(name))
                    continue;
                var key = name;
                for (var n = 2; !used.Add(key); n++)
                    key = $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}";
                target.AddEmbeddedFile(key, file.Bytes, file.MimeType, file.Description);
            }
        }
    }

    /// <summary>
    /// Drop claims the new file no longer meets: an invoice with no invoice XML, PDF/A level A
    /// without tags, and PDF/A when a combined file is not PDF/A.
    /// </summary>
    internal static void AdjustClaims(PdfDocument target, IReadOnlyList<PdfDocument> sources, bool attachmentsKept)
    {
        if (target.GetXmpMetadata() is not { Length: > 0 } bytes)
            return;
        string xmp;
        try { xmp = Encoding.UTF8.GetString(bytes); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return; }

        var changed = false;
        if (!attachmentsKept || !HasInvoiceAttachment(target))
        {
            var stripped = StripInvoiceClaim(xmp);
            if (stripped != xmp)
            {
                xmp = stripped;
                changed = true;
            }
        }

        var identity = PdfAIdentityXmp.TryParse(xmp);
        if (identity?.Conformance == "A" && target.Catalog.GetOptional("StructTreeRoot") == null)
        {
            xmp = ReplaceConformance(xmp, "B");
            changed = true;
        }

        if (identity != null && sources.Any(source => !source.TargetsPdfA))
        {
            xmp = StripPdfAClaim(xmp);
            changed = true;
        }

        if (!changed)
            return;
        WriteXmp(target, xmp);
    }

    internal static string? LeftOutSentence(IReadOnlyList<string> names) => names.Count switch
    {
        0 => null,
        1 => $"The attached file {names[0]} was left out.",
        _ => $"These attached files were left out: {string.Join(", ", names)}.",
    };

    internal static bool HasInvoiceAttachment(PdfDocument document) =>
        document.GetEmbeddedFiles().Any(file => file.PageNumber == null && FacturXInvoice.LooksLikeInvoice(file));

    private static void WriteXmp(PdfDocument document, string xmp)
    {
        if (document.Catalog.GetOptional("Metadata") is not { } metadata
            || document.Resolve(metadata) is not PdfStream stream)
            return;
        // Unfiltered metadata: DecodedData reads the encoded bytes, so both must change.
        stream.DecodedData = Encoding.UTF8.GetBytes(xmp);
        document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
    }

    private static string StripInvoiceClaim(string xmp)
    {
        xmp = Regex.Replace(xmp, @"<rdf:Description\b[^>]*(?:factur-x|zugferd|fx:)[\s\S]*?</rdf:Description>", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        xmp = Regex.Replace(xmp, @"\s(?:fx|zf):[A-Za-z]+\s*=\s*""[^""]*""", "",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return xmp;
    }

    private static string StripPdfAClaim(string xmp)
    {
        xmp = Regex.Replace(xmp, @"<pdfaid:(part|conformance|rev|amd|corr)\b[^>]*>[\s\S]*?</pdfaid:\1>", "",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        xmp = Regex.Replace(xmp, @"\spdfaid:(part|conformance|rev|amd|corr)\s*=\s*""[^""]*""", "",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return xmp;
    }

    private static string ReplaceConformance(string xmp, string value)
    {
        xmp = Regex.Replace(xmp, @"(<pdfaid:conformance\b[^>]*>)\s*A\s*(</pdfaid:conformance>)",
            $"${{1}}{value}${{2}}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        xmp = Regex.Replace(xmp, @"pdfaid:conformance\s*=\s*""A""", $@"pdfaid:conformance=""{value}""",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        return xmp;
    }
}
