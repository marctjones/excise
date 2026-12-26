using System.Text;
using Excise.Core.Graphics;
using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Edits that would make a PDF/A file invalid (#2757): embed a text-box font, use gray when
/// that is enough, and drop the PDF/A claim when the edit still cannot keep it.
/// </summary>
internal static class PdfAEdit
{
    internal static bool HasOutputIntent(PdfDocument document) =>
        document.Catalog.GetOptional("OutputIntents") != null;

    internal static PdfFont? EmbeddedTextFont(double size, string text)
    {
        foreach (var path in Candidates())
        {
            try
            {
                if (!File.Exists(path))
                    continue;
                var font = PdfFont.FromTrueType(File.ReadAllBytes(path), size);
                if (font.CanEncodeFully(text) || text.All(c => c < 128))
                    return font;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or InvalidOperationException)
            {
            }
        }
        return null;
    }

    internal static void AfterAnnotation(PdfDocument document, int pageNumber, bool rgb, bool transparency, bool unembeddedFont)
    {
        if (!document.TargetsPdfA)
            return;
        if (transparency)
            EnsurePageGroup(document, pageNumber);
        // Callers turn RGB to gray when there is no output intent. Drop the claim only if RGB remains, or the font is not embedded.
        if (unembeddedFont || (rgb && !HasOutputIntent(document)))
            DropClaim(document);
    }

    /// <summary>A colour the file can use. Without an output intent, RGB is turned to gray (#2757).</summary>
    internal static (double R, double G, double B) AllowedColor(PdfDocument document, double r, double g, double b)
    {
        if (!document.TargetsPdfA || HasOutputIntent(document))
            return (r, g, b);
        var y = 0.3 * r + 0.59 * g + 0.11 * b;
        return (y, y, y);
    }

    internal static string FillOp(PdfDocument document, double r, double g, double b)
    {
        var (cr, cg, cb) = AllowedColor(document, r, g, b);
        if (document.TargetsPdfA && !HasOutputIntent(document))
            return FormattableString.Invariant($"{cr:0.###} g");
        return FormattableString.Invariant($"{cr:0.###} {cg:0.###} {cb:0.###} rg");
    }

    internal static string StrokeOp(PdfDocument document, double r, double g, double b)
    {
        var (cr, cg, cb) = AllowedColor(document, r, g, b);
        if (document.TargetsPdfA && !HasOutputIntent(document))
            return FormattableString.Invariant($"{cr:0.###} G");
        return FormattableString.Invariant($"{cr:0.###} {cg:0.###} {cb:0.###} RG");
    }

    internal static void AfterRedactionBox(PdfDocument document, double r, double g, double b)
    {
        if (!document.TargetsPdfA)
            return;
        var gray = Math.Abs(r - g) < 0.001 && Math.Abs(g - b) < 0.001;
        // A black box is DeviceGray-safe. An RGB box on a file with no output intent is not (#2757).
        if (!gray && !HasOutputIntent(document))
            DropClaim(document);
    }

    internal static void DropClaim(PdfDocument document)
    {
        if (document.GetXmpMetadata() is not { Length: > 0 } bytes)
            return;
        string xmp;
        try { xmp = Encoding.UTF8.GetString(bytes); }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)) { return; }
        if (!PdfAIdentityXmp.DeclaresAnyIdentification(xmp))
            return;
        xmp = System.Text.RegularExpressions.Regex.Replace(
            xmp, @"<pdfaid:(part|conformance|rev|amd|corr)\b[^>]*>[\s\S]*?</pdfaid:\1>", "",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        xmp = System.Text.RegularExpressions.Regex.Replace(
            xmp, @"\spdfaid:(part|conformance|rev|amd|corr)\s*=\s*""[^""]*""", "",
            System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
        if (document.Catalog.GetOptional("Metadata") is { } metadata
            && document.Resolve(metadata) is PdfStream stream)
        {
            // Unfiltered metadata: DecodedData reads the encoded bytes, so both must change.
            stream.DecodedData = Encoding.UTF8.GetBytes(xmp);
            document.InvalidateDerivedState(PdfDocumentDerivedStateScope.Metadata);
        }
    }

    private static void EnsurePageGroup(PdfDocument document, int pageNumber)
    {
        var page = document.GetPage(pageNumber).Dictionary;
        if (page.GetOptional("Group") != null)
            return;
        var group = new PdfDictionary();
        group.SetName("Type", "Group");
        group.SetName("S", "Transparency");
        group.SetName("CS", HasOutputIntent(document) ? "DeviceRGB" : "DeviceGray");
        page["Group"] = group;
    }

    private static IEnumerable<string> Candidates()
    {
        if (OperatingSystem.IsWindows())
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            yield return Path.Combine(fonts, "arial.ttf");
            yield return Path.Combine(fonts, "calibri.ttf");
        }
        else if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts/Supplemental/Arial.ttf";
            yield return "/Library/Fonts/Arial.ttf";
            yield return "/System/Library/Fonts/Supplemental/Times New Roman.ttf";
        }
        else
        {
            yield return "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf";
            yield return "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf";
            yield return "/usr/share/fonts/truetype/liberation2/LiberationSans-Regular.ttf";
        }
    }
}
