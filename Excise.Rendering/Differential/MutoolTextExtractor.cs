using System;
using System.Globalization;
using System.IO;
using System.Xml;

namespace Excise.Rendering.Differential;

/// <summary>
/// Shells out to <c>mutool draw -F txt</c> to extract PDF page text — an
/// independent oracle for excise's own extraction. Only ever invoked as a
/// subprocess (never linked), matching the AGPL posture documented for
/// <see cref="MutoolReferenceRenderer"/> and in the repo's LICENSES.md.
///
/// Never throws: returns null when mutool isn't available or refuses
/// (timeout / non-zero exit / missing output), matching
/// <see cref="MutoolReferenceRenderer"/>'s convention so callers can treat
/// "no answer" as data, not an exception to catch.
/// </summary>
internal static class MutoolTextExtractor
{
    /// <summary>Extract text from a single page (1-based). Returns null when mutool isn't available or refuses.</summary>
    public static string? ExtractPage(string pdfPath, int pageNumber, int timeoutMs = 30_000)
        => ExtractRange(pdfPath, pageNumber.ToString(CultureInfo.InvariantCulture), timeoutMs, password: null);

    /// <summary>
    /// Extract text from a single page (1-based) of a password-protected
    /// PDF, using mutool's own independent decryption (<c>-p</c>) — not
    /// excise's. Returns null when mutool isn't available or refuses
    /// (including a wrong password).
    /// </summary>
    public static string? ExtractPage(string pdfPath, int pageNumber, string? password, int timeoutMs = 30_000)
        => ExtractRange(pdfPath, pageNumber.ToString(CultureInfo.InvariantCulture), timeoutMs, password);

    /// <summary>
    /// Extract every page in one mutool invocation instead of one process
    /// per page — measured ~9.6s vs. ~35s sequential (and ~14s even with
    /// 24-way parallel per-page calls) on a 126-page real-world document.
    /// Per-process spawn overhead, not compute, dominates at that page
    /// count, so one process for the whole document beats parallelizing
    /// many small ones. Returns null when mutool isn't available or
    /// refuses, matching <see cref="ExtractPage"/>. The result has exactly
    /// <paramref name="pageCount"/> entries (index 0 = page 1), even if
    /// mutool emitted warnings for individual pages along the way.
    /// </summary>
    public static string[]? ExtractAllPages(string pdfPath, int pageCount, int timeoutMs = 120_000)
        => ExtractAllPages(pdfPath, pageCount, password: null, timeoutMs);

    /// <summary>
    /// <see cref="ExtractAllPages(string, int, int)"/> for a password-protected PDF, using mutool's own
    /// independent decryption (<c>-p</c>). Returns null when mutool refuses, including a wrong password.
    /// </summary>
    public static string[]? ExtractAllPages(string pdfPath, int pageCount, string? password, int timeoutMs = 120_000)
    {
        if (pageCount <= 0) return Array.Empty<string>();

        var combined = ExtractRange(pdfPath, $"1-{pageCount.ToString(CultureInfo.InvariantCulture)}", timeoutMs, password);
        if (combined == null) return null;

        // mutool separates pages with a form-feed (0x0c); splitting yields
        // pageCount + 1 parts (trailing part after the last page's
        // form-feed is empty/whitespace) — verified directly against a
        // real 126-page fixture.
        var parts = combined.Split('\f');
        var pages = new string[pageCount];
        for (int i = 0; i < pageCount; i++)
            pages[i] = i < parts.Length ? parts[i] : "";
        return pages;
    }

    /// <summary>
    /// mutool's structured text for one page (<c>-F stext</c>): every character with its font
    /// name and its cell, in page points from the top-left of the page as mutool renders it.
    /// Returns the raw XML so a caller can cache it; parse it with <see cref="ParseCharBoxes"/>.
    /// Null when mutool isn't available or refuses.
    /// </summary>
    public static string? ExtractStext(string pdfPath, int pageNumber, string? password, int timeoutMs = 30_000)
    {
        if (!MutoolReferenceRenderer.IsAvailable) return null;

        var outPath = Path.Combine(Excise.Core.IO.PrivateTemp.Root,
            $"excise-mutool-stext-{Guid.NewGuid():N}.xml");
        var args = new List<string> { "draw" };
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("-p");
            args.Add(password);
        }
        args.AddRange(new[] { "-o", outPath, "-F", "stext", pdfPath, pageNumber.ToString(CultureInfo.InvariantCulture) });
        return ReferenceProcess.RunToTextFile("mutool", args, outPath, timeoutMs);
    }

    /// <summary>
    /// The page size and character cells in mutool <c>-F stext</c> XML. A cell is the
    /// bounding box of the character's quad. Null when the XML has no page element or
    /// cannot be read.
    /// </summary>
    public static MutoolStextPage? ParseCharBoxes(string stextXml)
    {
        try
        {
            using var reader = XmlReader.Create(new StringReader(stextXml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            double width = 0, height = 0;
            var havePage = false;
            var font = "";
            double size = 0;
            var horizontal = true;
            var chars = new List<MutoolCharBox>();
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                switch (reader.Name)
                {
                    case "page" when !havePage:
                        width = Number(reader.GetAttribute("width"));
                        height = Number(reader.GetAttribute("height"));
                        havePage = true;
                        break;
                    case "line":
                        horizontal = (reader.GetAttribute("dir") ?? "1 0") == "1 0";
                        break;
                    case "font":
                        font = reader.GetAttribute("name") ?? "";
                        size = Number(reader.GetAttribute("size"));
                        break;
                    case "char":
                        var quad = reader.GetAttribute("quad")?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (quad is not { Length: 8 }) break;
                        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                        for (var i = 0; i < 8; i += 2)
                        {
                            var x = Number(quad[i]);
                            var y = Number(quad[i + 1]);
                            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
                        }
                        chars.Add(new MutoolCharBox(reader.GetAttribute("c") ?? "", font, minX, minY, maxX, maxY,
                            size, horizontal ? Number(reader.GetAttribute("y")) : null));
                        break;
                }
            }

            return havePage ? new MutoolStextPage(width, height, chars) : null;
        }
        catch (XmlException)
        {
            return null;
        }

        static double Number(string? s)
            => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    private static string? ExtractRange(string pdfPath, string pageSpec, int timeoutMs, string? password)
    {
        if (!MutoolReferenceRenderer.IsAvailable) return null;

        var outPath = Path.Combine(Excise.Core.IO.PrivateTemp.Root,
            $"excise-mutool-text-{Guid.NewGuid():N}.txt");
        // -F txt makes mutool emit plain UTF-8 text (extracted by its
        // own text-merge engine, which is independent of excise).
        var args = new List<string> { "draw" };
        if (!string.IsNullOrEmpty(password))
        {
            args.Add("-p");
            args.Add(password);
        }
        args.AddRange(new[] { "-o", outPath, "-F", "txt", pdfPath, pageSpec });
        return ReferenceProcess.RunToTextFile("mutool", args, outPath, timeoutMs);
    }
}

/// <summary>A page of mutool structured text: its size in points and its character cells.</summary>
internal sealed record MutoolStextPage(double Width, double Height, IReadOnlyList<MutoolCharBox> Chars);

/// <summary>
/// One character from mutool structured text: its quad's bounding box in page points, top-left
/// origin (the advance across, mutool's own glyph outline up and down), the font size, and the
/// baseline for horizontal text (null for other directions).
/// </summary>
internal readonly record struct MutoolCharBox(
    string Text, string FontName, double Left, double Top, double Right, double Bottom,
    double FontSize = 0, double? Baseline = null);
