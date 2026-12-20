using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Authoring;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Validation;

/// <summary>
/// A light <b>structural</b> PDF/A conformance check for the document-level
/// markers excise itself emits (<see cref="PdfDocumentBuilder.PdfA"/>): the XMP
/// <c>pdfaid</c> identifier at the requested part/level, an sRGB OutputIntent,
/// and a trailer <c>/ID</c>. It exists so excise can verify its own emitted
/// PDF/A round-trips with the required structures intact.
///
/// <para><b>Not a full PDF/A validator.</b> It does not verify font embedding,
/// colour spaces, transparency, encryption absence, or the hundreds of other
/// ISO 19005 clauses. <see cref="ValidationReport.UncoveredCheckpoints"/> lists
/// the gaps; use veraPDF for an authoritative verdict.</para>
/// </summary>
public static class PdfAStructuralValidator
{
    private static readonly string[] Uncovered =
    {
        "Font embedding and completeness (all fonts embedded, /CIDSet for subset CID fonts)",
        "Colour-space and OutputIntent ICC-profile correctness (presence, header signature and major version only)",
        "Transparency, JavaScript, embedded-file, and encryption prohibitions",
        "Annotation and action restrictions",
        "Full XMP schema and Info/XMP consistency validation (only pdfaid keys are parsed)",
        "All remaining ISO 19005 clauses",
    };

    /// <summary>
    /// Structurally check <paramref name="document"/> for the PDF/A markers of the
    /// given <paramref name="conformance"/> level.
    /// </summary>
    public static ValidationReport Validate(PdfDocument document, PdfAConformance conformance)
    {
        if (document == null) throw new ArgumentNullException(nameof(document));

        var standard = conformance == PdfAConformance.PdfA1B
            ? ConformanceStandard.PdfA1B
            : ConformanceStandard.PdfA2B;
        int expectedPart = conformance == PdfAConformance.PdfA1B ? 1 : 2;

        var results = new List<ValidationResult>();

        // XMP metadata packet with the pdfaid identifier at the expected
        // part/level. Read through PdfAIdentityXmp — the one pdfaid parser
        // (#1524/#1526) — not a substring match: this used to test for
        // "pdfaid:part>{n}", i.e. the ELEMENT spelling only, and so reported
        // Fail on a file that declares its identification in the attribute
        // serialisation XMP equally permits. The declared tokens are compared
        // exactly, so nothing this rule accepted before is accepted now on
        // weaker evidence.
        string xmp = ReadXmp(document);
        bool hasPart = PdfAIdentityXmp.ReadDeclaredPart(xmp)
            == expectedPart.ToString(System.Globalization.CultureInfo.InvariantCulture);
        bool hasLevel = PdfAIdentityXmp.ReadDeclaredConformance(xmp) == "B";
        // §6.7.11 names the schema by its namespace URI, not by the prefix the
        // shared parser reads: a pdfaid prefix bound to another URI is a
        // different schema (Isartor 6-7-11-t01-fail-b binds .../id.html).
        bool pdfaidNamespace = PdfAIdNamespaceIsBound(xmp);
        results.Add(new ValidationResult(
            "A-XmpPdfaId",
            $"XMP metadata declares pdfaid:part {expectedPart} and conformance B in the {PdfAIdNamespace} schema.",
            RuleSeverity.Error,
            (hasPart && hasLevel && pdfaidNamespace) ? RuleStatus.Pass : RuleStatus.Fail,
            location: "Catalog/Metadata",
            reference: "ISO 19005-1/-2 §6.7.11 (metadata)"));

        // sRGB OutputIntent with a destination profile.
        bool hasOutputIntent = HasOutputIntent(document, out string oiDetail);
        if (hasOutputIntent && !OutputIntentProfilesAreOneIcc(document, conformance, out string profileDetail))
        {
            hasOutputIntent = false;
            oiDetail = profileDetail;
        }
        results.Add(new ValidationResult(
            "A-OutputIntent",
            "Presence only: a GTS_PDFA1 OutputIntent with a /DestOutputProfile is present and is an ICC v2 profile. " +
            "Whether device-dependent colour is used without one (§6.2.3.3) is not checked.",
            RuleSeverity.Error,
            hasOutputIntent ? RuleStatus.Pass : RuleStatus.Fail,
            location: "Catalog/OutputIntents" + (oiDetail.Length > 0 ? $" ({oiDetail})" : ""),
            reference: "ISO 19005-1/-2 §6.2.2 (output intent)"));

        // Trailer /ID — required for a conformant file.
        bool hasId = document.Trailer.ContainsKey("ID");
        results.Add(new ValidationResult(
            "A-TrailerId",
            "The trailer has a file identifier (/ID).",
            RuleSeverity.Error,
            hasId ? RuleStatus.Pass : RuleStatus.Fail,
            location: "Trailer/ID",
            reference: "ISO 19005-1/-2 §6.1.3 (file structure)"));

        // ISO 19005-1 §6.1.3 and 19005-2 §6.1.3: "The keyword Encrypt shall not
        // be used in the trailer dictionary."
        bool encrypted = document.Trailer.ContainsKey("Encrypt");
        results.Add(new ValidationResult(
            "A-TrailerNoEncrypt",
            "The trailer has no /Encrypt entry.",
            RuleSeverity.Error,
            encrypted ? RuleStatus.Fail : RuleStatus.Pass,
            location: "Trailer/Encrypt",
            reference: "ISO 19005-1/-2 §6.1.3 (file structure)"));

        // §6.1.3 file trailer rules that need the file's bytes, not the parsed
        // document: nothing after the last %%EOF, and in a linearized file the
        // first-page trailer /ID equals the last trailer's. One source-bytes read,
        // shared by both.
        // ISO 19005-1 rules; not confirmed for -2, so the rule is not emitted there.
        var source = conformance == PdfAConformance.PdfA1B ? document.TryReadSourceBytes(MaxSourceBytes) : null;
        string fileTrailerDetail = "";
        bool fileTrailerOk = source == null || FileTrailerIsClean(source, out fileTrailerDetail);
        if (conformance == PdfAConformance.PdfA1B) results.Add(new ValidationResult(
            "A-FileTrailer",
            "Nothing but white space follows the last %%EOF, and a linearized file's first-page trailer /ID equals its last trailer's.",
            RuleSeverity.Error,
            fileTrailerOk ? RuleStatus.Pass : RuleStatus.Fail,
            location: "File trailer" + (fileTrailerDetail.Length > 0 ? $" ({fileTrailerDetail})" : ""),
            reference: "ISO 19005-1 §6.1.3 (file trailer)"));

        return new ValidationReport(standard, results, Uncovered);
    }

    private const long MaxSourceBytes = 512L * 1024 * 1024;

    private static readonly System.Text.RegularExpressions.Regex TrailerId = new(
        "/ID\\s*\\[\\s*<(?<a>[0-9A-Fa-f\\s]*)>\\s*<(?<b>[0-9A-Fa-f\\s]*)>",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    private static bool FileTrailerIsClean(byte[] src, out string detail)
    {
        detail = "";
        int eof = LastIndexOf(src, "%%EOF"u8, src.Length);
        if (eof < 0) return true; // no %%EOF at all: a different (structural) defect
        for (int i = eof + 5; i < src.Length; i++)
        {
            byte b = src[i];
            if (b is 0x0A or 0x0D or 0x20 or 0x09 or 0x0C or 0x00) continue;
            detail = "data after the last %%EOF";
            return false;
        }

        // Linearized: the linearization dictionary is the first object, in the first 1 KB.
        int head = Math.Min(src.Length, 1024);
        if (IndexOf(src.AsSpan(0, head), "/Linearized"u8) < 0) return true;
        // The file's final startxref may point at the first-page section, so the
        // parsed Trailer is not necessarily the LAST one: read both from the bytes.
        int firstKw = IndexOf(src, "trailer"u8);
        int lastKw = LastIndexOf(src, "trailer"u8, src.Length);
        if (firstKw < 0 || lastKw <= firstKw) return true; // xref-stream trailers: not read here
        try
        {
            var first = TrailerIdAt(src, firstKw);
            var last = TrailerIdAt(src, lastKw);
            if (first != null && last != null && first != last)
            {
                detail = "linearized file: first-page trailer /ID differs from the last trailer's";
                return false;
            }
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException) { }
        return true;
    }

    /// <summary>The <c>/ID</c> of the trailer dictionary at <paramref name="keyword"/>, as hex, or null.</summary>
    private static string? TrailerIdAt(byte[] src, int keyword)
    {
        int end = IndexOf(src.AsSpan(keyword), "startxref"u8);
        if (end < 0) return null;
        var m = TrailerId.Match(System.Text.Encoding.Latin1.GetString(src, keyword, end));
        return m.Success
            ? Convert.ToHexString(Hex(m.Groups["a"].Value)) + "/" + Convert.ToHexString(Hex(m.Groups["b"].Value))
            : null;
    }

    private static byte[] Hex(string s)
    {
        var digits = new string(s.Where(Uri.IsHexDigit).ToArray());
        if (digits.Length % 2 == 1) digits += "0";
        return Convert.FromHexString(digits);
    }

    private static int IndexOf(ReadOnlySpan<byte> hay, ReadOnlySpan<byte> needle) => hay.IndexOf(needle);

    private static int LastIndexOf(byte[] hay, ReadOnlySpan<byte> needle, int end) =>
        hay.AsSpan(0, end).LastIndexOf(needle);

    private static string ReadXmp(PdfDocument doc)
    {
        if (doc.Resolve(doc.Catalog.GetOptional("Metadata") ?? PdfNull.Instance) is not PdfStream s)
            return "";
        try { return s.GetDecodedString(System.Text.Encoding.UTF8); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return ""; }
    }

    private const string PdfAIdNamespace = "http://www.aiim.org/pdfa/ns/id/";

    private static readonly System.Text.RegularExpressions.Regex PdfAIdNamespaceBinding = new(
        "xmlns:pdfaid\\s*=\\s*(?:\"(?<uri>[^\"]{0,256})\"|'(?<uri>[^']{0,256})')",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(2));

    /// <summary>
    /// Every binding of the <c>pdfaid</c> prefix in the packet is the PDF/A
    /// Identification schema URI, and there is at least one.
    /// </summary>
    private static bool PdfAIdNamespaceIsBound(string xmp)
    {
        try
        {
            var bindings = PdfAIdNamespaceBinding.Matches(xmp);
            if (bindings.Count == 0) return false;
            foreach (System.Text.RegularExpressions.Match m in bindings)
                if (m.Groups["uri"].Value != PdfAIdNamespace) return false;
            return true;
        }
        catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// ISO 19005-1/-2 §6.2.2: when the OutputIntents array has more than one
    /// entry, every <c>/DestOutputProfile</c> is the SAME indirect object, and that
    /// object is an ICC profile stream. "ICC profile" is checked only as far as its
    /// header: at least the 128-byte header (ICC.1 §7.2) with the <c>acsp</c>
    /// signature at byte 36. Not a full profile validation.
    /// </summary>
    private static bool OutputIntentProfilesAreOneIcc(PdfDocument doc, PdfAConformance conformance, out string detail)
    {
        detail = "";
        if (doc.Resolve(doc.Catalog.GetOptional("OutputIntents") ?? PdfNull.Instance) is not PdfArray arr)
            return true;

        PdfReference? first = null;
        foreach (var item in arr)
        {
            if (doc.Resolve(item) is not PdfDictionary oi) continue;
            var raw = oi.GetOptional("DestOutputProfile");
            if (raw == null) continue;

            if (raw is PdfReference reference)
            {
                if (first == null) first = reference;
                else if (!first.Equals(reference))
                {
                    detail = "OutputIntents name different /DestOutputProfile objects";
                    return false;
                }
            }
            else if (first != null || arr.Count > 1)
            {
                detail = "a /DestOutputProfile is not an indirect object shared by every OutputIntent";
                return false;
            }

            if (doc.Resolve(raw) is not PdfStream profile)
            {
                detail = "/DestOutputProfile is not a stream";
                return false;
            }

            byte[] bytes;
            try { bytes = profile.DecodedData; }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                detail = "/DestOutputProfile does not decode";
                return false;
            }

            // ISO 19005-1 §6.2.2 only (ISO 19005-2 is PDF 1.7 based and allows v4): ICC.1:1998-09 / ICC.1:2001-12, i.e. a v2 profile; the version
            // is the major number in header byte 8. A v4 profile is not allowed.
            if (conformance == PdfAConformance.PdfA1B && bytes.Length > 8 && bytes[8] > 2)
            {
                detail = $"/DestOutputProfile is ICC v{bytes[8]}; PDF/A-1 allows v2 or earlier";
                return false;
            }

            if (bytes.Length < 128 || bytes[36] != (byte)'a' || bytes[37] != (byte)'c'
                || bytes[38] != (byte)'s' || bytes[39] != (byte)'p')
            {
                detail = "/DestOutputProfile is not an ICC profile (no 128-byte header with 'acsp')";
                return false;
            }
        }

        return true;
    }

    private static bool HasOutputIntent(PdfDocument doc, out string detail)
    {
        detail = "";
        if (doc.Resolve(doc.Catalog.GetOptional("OutputIntents") ?? PdfNull.Instance) is not PdfArray arr)
            return false;
        foreach (var item in arr)
        {
            if (doc.Resolve(item) is not PdfDictionary oi) continue;
            bool isPdfA = doc.Resolve(oi.GetOptional("S") ?? PdfNull.Instance) is PdfName s && s.Value == "GTS_PDFA1";
            bool hasProfile = oi.ContainsKey("DestOutputProfile");
            if (isPdfA && hasProfile)
            {
                detail = "GTS_PDFA1 + DestOutputProfile";
                return true;
            }
        }
        return false;
    }
}
