using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Removal;

/// <summary>
/// #1906 — once a width-closing policy moves the text after a removed run, the
/// decorations drawn for that text move with it: an underline of a word that
/// moved, and one that spans the removed run and a neighbour, which shrinks by
/// the closed width. Left in place, each stated the removed width. A rule past
/// the line's ink stays. Also the markers of earlier redactions on the line
/// (#1904), which a later redaction moves like any other decoration.
///
/// <para>Where things are is read from mutool: glyph positions from
/// <c>-F stext</c>, decorations from the ink of a mutool render; the term must
/// be gone from mutool's text and from every stream of the saved file.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class RedactionWidthDecorationTests : IDisposable
{
    private const double Size = 12;
    private const double Baseline = 500;
    private const double LineX = 50;
    private const int Dpi = 144;
    private const string Line = "Pack my box with SECRET liquor jugs today";

    /// <summary>An underline band below the descenders.</summary>
    private const double UnderlineY = Baseline - 5, UnderlineH = 1;

    private readonly List<string> _temp = new();

    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    public void AnUnderlineOfAWordThatMoved_MovesWithIt(WidthPolicy policy)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var (x0, x1) = Span(Line, "liquor");
        var (before, after) = Redact(Line, "SECRET", policy, Underline(x0, x1));

        var (left, right) = InkInUnderlineBand(after);
        var word = StartOf(after, 'l');
        left.Should().BeApproximately(word - (StartOf(before, 'l') - x0), 0.6, "the underline starts under its word");
        (right - left).Should().BeApproximately(x1 - x0, 0.6, "the underline keeps its word's length");
    }

    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    public void AnUnderlineSpanningTheTermAndANeighbour_ShrinksToWhatIsLeft(WidthPolicy policy)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var (x0, _) = Span(Line, "SECRET");
        var (_, x1) = Span(Line, "liquor");
        var (_, after) = Redact(Line, "SECRET", policy, Underline(x0, x1));

        var (left, right) = InkInUnderlineBand(after);
        left.Should().BeApproximately(x0, 0.6, "the text before the term did not move");
        right.Should().BeApproximately(EndOf(after, "liquor"), 0.6, "it still ends under the end of its neighbour");
    }

    [Theory]
    [InlineData(WidthPolicy.CloseGap)]
    [InlineData(WidthPolicy.FixedMarker)]
    public void TheDecoratedLineDoesNotDependOnTheRemovedWidth(WidthPolicy policy)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        string Render(string secret)
        {
            var line = Line.Replace("SECRET", secret);
            var (x0, _) = Span(line, secret);
            var (_, x1) = Span(line, "liquor");
            var (w0, w1) = Span(line, "jugs");
            var (_, after) = Redact(line, secret, policy, Underline(x0, x1) + Underline(w0, w1));
            return after;
        }

        using var a = MutoolReferenceRenderer.RenderPage(Render("SECRET"), 1, Dpi);
        using var b = MutoolReferenceRenderer.RenderPage(Render("MUCHWIDERSECRET"), 1, Dpi);
        DifferingPixels(a!, b!).Should().BeLessThan(20,
            "an underline left at its old place or length differs over the width it states");
    }

    [Fact]
    public void ALinkAnnotationOnAWordThatMoved_MovesWithIt()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // A link over the term itself is removed by the area scrub; one over a
        // word after it stays and, left in place, stood off its word by the
        // closed width.
        var (x0, x1) = Span(Line, "liquor");
        var link = $"<< /Type /Annot /Subtype /Link /Rect [{Fmt(x0)} {Fmt(Baseline - 3)} {Fmt(x1)} {Fmt(Baseline + 10)}] " +
                   $"/QuadPoints [{Fmt(x0)} {Fmt(Baseline + 10)} {Fmt(x1)} {Fmt(Baseline + 10)} {Fmt(x0)} {Fmt(Baseline - 3)} {Fmt(x1)} {Fmt(Baseline - 3)}] " +
                   "/Border [0 0 0] /A << /S /URI /URI (https://example.com/) >> >>";
        var (before, after) = Redact(Line, "SECRET", WidthPolicy.CloseGap, "", link);

        using var doc = PdfDocument.Open(File.ReadAllBytes(after));
        var annot = (PdfDictionary)doc.Resolve(((PdfArray)doc.Resolve(doc.GetPage(1).Dictionary["Annots"]))[0]);
        var rect = Numbers((PdfArray)doc.Resolve(annot["Rect"]));
        var quads = Numbers((PdfArray)doc.Resolve(annot["QuadPoints"]));
        var moved = StartOf(after, 'l') - StartOf(before, 'l');
        moved.Should().BeLessThan(-10, "the word moved left by the closed width");
        rect[0].Should().BeApproximately(x0 + moved, 0.05, "the link moved with its word");
        rect[2].Should().BeApproximately(x1 + moved, 0.05);
        quads.Where((_, i) => i % 2 == 0).Min().Should().BeApproximately(rect[0], 0.05);
        quads.Where((_, i) => i % 2 == 0).Max().Should().BeApproximately(rect[2], 0.05);
    }

    [Fact]
    public void ARulePastTheLinesInk_StaysWhereItWas()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var (_, after) = Redact(Line, "SECRET", WidthPolicy.CloseGap, Underline(20, 560));
        var (left, right) = InkInUnderlineBand(after);
        left.Should().BeApproximately(20, 0.6);
        right.Should().BeApproximately(560, 0.6);
    }

    [Theory]
    [InlineData("box", "WIDERBOXES")]
    [InlineData("jugs", "WIDERJUGSXX")]
    public void SequentialFixedMarkerRedactions_OnACentredLine_DoNotDependOnTheRemovedWidths(string second, string widerSecond)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        // The first redaction's marker is a filled box on the line; the second
        // re-centres the line and moves that marker with the text around it.
        // Left behind, it stood off its text by half the second term's width.
        string Render(string secret, string then)
        {
            var line = Line.Replace("SECRET", secret).Replace(second, then);
            var x = 300 - NaturalWidth(line) / 2;
            var bytes = Fixture($"BT /F1 12 Tf {Fmt(x)} {Fmt(Baseline)} Td ({line}) Tj ET\n" + Paragraph(line), null);
            foreach (var term in new[] { secret, then })
            {
                using var doc = PdfDocument.Open(bytes);
                doc.RedactText(term, RedactionOptions.Default with { Width = WidthPolicy.FixedMarker })
                    .VerifiedRemovals.Should().Be(1);
                doc.RedactionLedger.WidthNotes.Should().BeEmpty();
                bytes = doc.SaveToBytes();
            }
            var path = WriteTemp(bytes);
            foreach (var term in new[] { secret, then })
            {
                Excise.TestSupport.SavedPdfLeakScanner.FindTerm(bytes, term).Should().BeEmpty();
                (MutoolTextExtractor.ExtractPage(path, 1) ?? "").Should().NotContain(term);
            }
            MarkersSitInTheirGaps(path);
            return path;
        }

        using var a = MutoolReferenceRenderer.RenderPage(Render("SECRET", second), 1, Dpi);
        using var b = MutoolReferenceRenderer.RenderPage(Render("MUCHWIDERSECRET", widerSecond), 1, Dpi);
        DifferingPixels(a!, b!).Should().BeLessThan(20,
            "a marker left behind by its re-centred line stands apart from it by a removed width");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Every marker on the redacted line covers no glyph and has the text it
    /// was drawn beside within half an em on both sides: it moved with its line.
    /// </summary>
    private static void MarkersSitInTheirGaps(string path)
    {
        var glyphs = LineGlyphs(path);
        var widths = glyphs.Select(g => NaturalWidth(g.Char)).ToList();
        using var doc = PdfDocument.Open(File.ReadAllBytes(path));
        var markers = doc.GetPage(1).GetContentStream().Operators
            .Where(op => op.Name is "f" or "F" && op.BoundingBox is { } b && b.Normalize().Bottom < Baseline + 1 && b.Normalize().Top > Baseline + 1)
            .Select(op => op.BoundingBox!.Value.Normalize())
            .ToList();
        markers.Should().HaveCount(2);
        foreach (var m in markers)
        {
            var before = glyphs.Select((g, i) => g.X + widths[i]).Where(end => end <= m.Left + 0.05).DefaultIfEmpty(double.NaN).Max();
            var after = glyphs.Where(g => g.X >= m.Right - 0.05).Select(g => g.X).DefaultIfEmpty(double.NaN).Min();
            glyphs.Select((g, i) => (g.X, End: g.X + widths[i]))
                .Should().NotContain(g => g.End > m.Left + 0.3 && g.X < m.Right - 0.3, "a marker covers no kept glyph");
            // One Helvetica space (3.34 pt) between the marker and each neighbour.
            (m.Left - before).Should().BeInRange(0, 4, "the text before the marker is beside it");
            (after - m.Right).Should().BeInRange(0, 4, "the text after the marker is beside it");
        }
    }

    /// <summary>Lines above and below at the same centre, so the redacted line reads as centred.</summary>
    private static string Paragraph(string line)
    {
        var sb = new StringBuilder();
        foreach (var (text, dy) in new[] { ("Sphinx of black quartz judge my vow", 14.4), ("How vexingly quick daft zebras jump", -14.4) })
            sb.Append($"BT /F1 12 Tf {Fmt(300 - NaturalWidth(text) / 2)} {Fmt(Baseline + dy)} Td ({text}) Tj ET\n");
        return sb.ToString();
    }

    private (string Before, string After) Redact(
        string line, string term, WidthPolicy policy, string decorations, string? annotation = null)
    {
        var content = $"BT /F1 12 Tf {Fmt(LineX)} {Fmt(Baseline)} Td ({line}) Tj ET\n" + decorations;
        var original = Fixture(content, annotation);
        byte[] saved;
        using (var doc = PdfDocument.Open(original))
        {
            doc.RedactText(term, RedactionOptions.Default with { Width = policy, DrawBox = policy == WidthPolicy.FixedMarker })
                .VerifiedRemovals.Should().Be(1);
            saved = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, term).Should().BeEmpty();
        var after = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(after, 1) ?? "").Should().NotContain(term);
        return (WriteTemp(original), after);
    }

    private static string Underline(double x0, double x1) =>
        $"0 g {Fmt(x0)} {Fmt(UnderlineY)} {Fmt(x1 - x0)} {Fmt(UnderlineH)} re f\n";

    /// <summary>Page-space x extent of <paramref name="word"/> in <paramref name="line"/> as set at <see cref="LineX"/> — fixture construction.</summary>
    private static (double X0, double X1) Span(string line, string word)
    {
        var at = line.IndexOf(word, StringComparison.Ordinal);
        return (LineX + NaturalWidth(line[..at]), LineX + NaturalWidth(line[..(at + word.Length)]));
    }

    private static double NaturalWidth(string text)
    {
        if (text.Length == 0) return 0;
        using var doc = PdfDocument.Open(Fixture($"BT /F1 12 Tf 0 0 Td ({text}) Tj ET", null));
        return doc.GetPage(1).Letters.Max(l => l.StartX + l.Width);
    }

    /// <summary>mutool's x for the first <paramref name="c"/> on the redacted line.</summary>
    private static double StartOf(string path, char c) =>
        LineGlyphs(path).First(g => g.Char == c.ToString()).X;

    /// <summary>The right end of <paramref name="word"/> on the redacted line, from mutool's positions and Helvetica's advance.</summary>
    private static double EndOf(string path, string word)
    {
        var glyphs = LineGlyphs(path);
        var text = string.Concat(glyphs.Select(g => g.Char));
        var at = text.IndexOf(word, StringComparison.Ordinal);
        at.Should().BeGreaterThanOrEqualTo(0);
        return glyphs[at].X + NaturalWidth(word);
    }

    private static List<MutoolGlyphPositions.Glyph> LineGlyphs(string path) =>
        MutoolGlyphPositions.ExtractPage(path, 1)!
            .Where(g => Math.Abs(g.Y - (792 - Baseline)) < 3 && g.Char != " ")
            .OrderBy(g => g.X).ToList();

    /// <summary>Leftmost and rightmost ink (page-space x) in the underline band of a mutool render.</summary>
    private static (double Left, double Right) InkInUnderlineBand(string path)
    {
        using var bitmap = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        bitmap.Should().NotBeNull();
        var scale = Dpi / 72.0;
        var row = (int)Math.Round((792 - (UnderlineY + UnderlineH / 2)) * scale);
        var ink = Enumerable.Range(0, bitmap!.Width).Where(x => bitmap.GetPixel(x, row).Red < 128).ToList();
        ink.Should().NotBeEmpty("the underline is drawn");
        return (ink.Min() / scale, (ink.Max() + 1) / scale);
    }

    private static int DifferingPixels(SKBitmap a, SKBitmap b)
    {
        var n = 0;
        for (var y = 0; y < a.Height; y++)
            for (var x = 0; x < a.Width; x++)
            {
                var p = a.GetPixel(x, y);
                var q = b.GetPixel(x, y);
                if (Math.Abs(p.Red - q.Red) + Math.Abs(p.Green - q.Green) + Math.Abs(p.Blue - q.Blue) > 96) n++;
            }
        return n;
    }

    private static double[] Numbers(PdfArray array) =>
        Enumerable.Range(0, array.Count).Select(i => array[i].TryGetNumber(out var v) ? v : double.NaN).ToArray();

    private static string Fmt(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-decor-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch { /* best effort */ }
        }
    }

    private static byte[] Fixture(string content, string? annotation)
    {
        var page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 600 792] /Contents 4 0 R " +
                   "/Resources << /Font << /F1 5 0 R >> >>" + (annotation != null ? " /Annots [6 0 R]" : "") + " >>";
        var bodies = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            page,
            $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        if (annotation != null) bodies.Add(annotation);
        using var ms = new MemoryStream();
        void Write(string value) => ms.Write(Encoding.Latin1.GetBytes(value));
        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Count + 1];
        for (var i = 0; i < bodies.Count; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Count; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Count + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
