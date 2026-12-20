using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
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
/// #2062 — under FixedMarker, a match on a quarter-turned line got a marker
/// laid out in page space ACROSS the line (two ems of x, the removed run's
/// extent along it), and the line was closed with no room kept, so the marker
/// covered the kept text after the term and reached toward the next line. The
/// marker now lies along the baseline (two rendered ems), spans the line
/// across it, and the run keeps exactly that room.
///
/// <para>Glyph cells are read from <c>mutool -F stext</c> quads, the marker
/// from the saved stream's fill; the term must be gone from mutool's text and
/// from every stream.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public class RedactionTurnedLineMarkerTests : IDisposable
{
    private const double Em = 36;
    private const int Dpi = 72;

    /// <summary>Text matrix for each quarter turn: the baseline runs up, down or right-to-left.</summary>
    public static TheoryData<string, string, string> Turns => new()
    {
        { "up", "0 36 -36 0 300 100 Tm", "0 36 -36 0 343 100 Tm" },
        { "down", "0 -36 36 0 300 700 Tm", "0 -36 36 0 257 700 Tm" },
        { "leftward", "-36 0 0 -36 560 400 Tm", "-36 0 0 -36 560 357 Tm" },
    };

    [Theory]
    [MemberData(nameof(Turns))]
    public void TheMarkerLiesAlongTheLine_AndCoversNoKeptText(string turn, string line, string next)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        _ = turn;

        var path = Redact(line, next, "ALBERT");
        var marker = Markers(File.ReadAllBytes(path)).Should().ContainSingle().Subject;
        var kept = Cells(path);
        kept.Select(c => c.Char).Should().Contain(new[] { "R", "f", "N", "k" }, "the kept text and the next line are drawn");

        var alongY = line.StartsWith("0 ", StringComparison.Ordinal);
        (alongY ? marker.Height : marker.Width).Should().BeApproximately(2 * Em, 0.5, "two ems along the baseline");
        (alongY ? marker.Width : marker.Height).Should().BeLessThan(Em * 1.25, "across, it spans one line");
        kept.Should().NotContain(c => Overlap(c.Box, marker) > 0.5,
            "the marker covers none of the kept text, on its line or the next");
        var gap = kept.Where(c => c.Char == "R").Select(c => Distance(c.Box, marker)).Single();
        gap.Should().BeLessThan(0.5 * Em, "the kept text after the term starts beside the marker");
    }

    [Theory]
    [MemberData(nameof(Turns))]
    public void TheRedactedPageDoesNotDependOnTheRemovedWidth(string turn, string line, string next)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        _ = turn;

        using var a = MutoolReferenceRenderer.RenderPage(Redact(line, next, "ALBERT"), 1, Dpi);
        using var b = MutoolReferenceRenderer.RenderPage(Redact(line, next, "ALBERTINEWIDE"), 1, Dpi);
        DifferingPixels(a!, b!).Should().BeLessThan(20,
            "the kept text after a closed-up term, and the marker, stand where they would for any term");
    }

    [Fact]
    public void SpecialCharacters_OnATurnedLine_DoNotStateTheirWidth()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        const string line = "0 36 -36 0 300 100 Tm", next = "0 36 -36 0 343 100 Tm";
        using var a = MutoolReferenceRenderer.RenderPage(Redact(line, next, "($1.25)"), 1, Dpi);
        using var b = MutoolReferenceRenderer.RenderPage(Redact(line, next, "($1,234,567.89)"), 1, Dpi);
        DifferingPixels(a!, b!).Should().BeLessThan(20);
    }

    /// <summary>Text matrices for two markers on one line: the line, the next line, and the page width.</summary>
    public static TheoryData<string, string, string, double, bool> TwoMarkerTurns()
    {
        var data = new TheoryData<string, string, string, double, bool>();
        foreach (var sequential in new[] { false, true })
        {
            data.Add("up", "0 36 -36 0 300 60 Tm", "0 36 -36 0 343 60 Tm", 600, sequential);
            data.Add("down", "0 -36 36 0 300 780 Tm", "0 -36 36 0 257 780 Tm", 600, sequential);
            // Upside down: the next line is on this line's ascender side, so it
            // sits 1.25 em off, clear of a full ascent cell plus its own descent.
            data.Add("leftward", "-36 0 0 -36 1150 400 Tm", "-36 0 0 -36 1150 355 Tm", 1200, sequential);
        }
        return data;
    }

    /// <summary>
    /// Two markers on one turned line: the same term twice in one call, and a
    /// second redaction of a term before the first along the line. Each
    /// marker sits in its own gap whatever both removed widths are.
    /// </summary>
    [Theory]
    [MemberData(nameof(TwoMarkerTurns))]
    public void TwoMarkersOnATurnedLine_EachSitsInItsGap(string turn, string line, string next, double pageWidth, bool sequential)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        _ = turn;

        var alongY = line.StartsWith("0 ", StringComparison.Ordinal);
        string Run(string first, string second)
        {
            var text = sequential ? $"Re {second} to {first} Ref." : $"Re {first} to {first} Ref.";
            var bytes = Fixture($"BT /F1 1 Tf {line} ({text}) Tj ET\nBT /F1 1 Tf {next} (Next line kept) Tj ET\n", pageWidth);
            foreach (var term in sequential ? new[] { first, second } : new[] { first })
            {
                using var doc = PdfDocument.Open(bytes);
                doc.RedactText(term, RedactionOptions.Default with { Width = WidthPolicy.FixedMarker })
                    .VerifiedRemovals.Should().Be(sequential ? 1 : 2);
                bytes = doc.SaveToBytes();
            }
            foreach (var term in new[] { first, second })
                Excise.TestSupport.SavedPdfLeakScanner.FindTerm(bytes, term).Should().BeEmpty();
            var path = WriteTemp(bytes);
            var markers = Markers(bytes);
            markers.Should().HaveCount(2);
            var kept = Cells(path);
            foreach (var m in markers)
            {
                (alongY ? m.Height : m.Width).Should().BeApproximately(2 * Em, 0.5);
                kept.Should().NotContain(c => Overlap(c.Box, m) > 0.5, "a marker covers no kept glyph");
                // The kept glyphs of the marker's own line: they share its extent across the line.
                kept.Where(c => alongY ? c.Box.Left < m.Right && c.Box.Right > m.Left : c.Box.Bottom < m.Top && c.Box.Top > m.Bottom)
                    .Min(c => Distance(c.Box, m))
                    .Should().BeLessThan(0.5 * Em, "each marker sits beside kept text");
            }
            return path;
        }

        using var a = MutoolReferenceRenderer.RenderPage(Run("ALBERT", "BOB"), 1, Dpi);
        using var b = MutoolReferenceRenderer.RenderPage(Run("ALBERTINE", "BOBBYJO"), 1, Dpi);
        DifferingPixels(a!, b!).Should().BeLessThan(20);
    }

    /// <summary>An area redaction's marker is the area; the line keeps room up to its far edge.</summary>
    [Fact]
    public void AreaRedaction_OnATurnedLine_KeepsTheTextAfterItOutOfTheArea()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = Fixture("BT /F1 1 Tf 0 36 -36 0 300 100 Tm (Name: ALBERT Ref.) Tj ET\n");
        var area = new PdfRectangle(260, 200, 310, 330);
        using (var doc = PdfDocument.Open(bytes))
        {
            doc.GetPage(1).RedactAreas(new[] { area }, RedactionOptions.Default with { Width = WidthPolicy.FixedMarker });
            bytes = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(bytes, "ALBERT").Should().BeEmpty();
        var kept = Cells(WriteTemp(bytes));
        kept.Select(c => c.Char).Should().Contain("R");
        kept.Should().NotContain(c => Overlap(c.Box, area) > 0.5, "nothing kept moves under the area");
    }

    [Fact]
    public void QuantizeGap_OnATurnedLine_KeepsTheKeptTextOffTheRemovedRun()
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");

        var bytes = Fixture("BT /F1 1 Tf 0 36 -36 0 300 100 Tm (Name: ALBERT Ref.) Tj ET\n");
        // "f" of "Ref.": where the kept text after the removed run starts.
        double After(byte[] pdf) => Cells(WriteTemp(pdf)).Single(c => c.Char == "f").Box.Bottom;
        var original = After(bytes);
        using (var doc = PdfDocument.Open(bytes))
        {
            doc.RedactText("ALBERT", RedactionOptions.Default with { Width = WidthPolicy.QuantizeGap });
            bytes = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(bytes, "ALBERT").Should().BeEmpty();
        // ALBERT is 3.89 em of Helvetica at 36 pt; its bucket is 4 em.
        (After(bytes) - original).Should().BeApproximately((4 - 3.89) * Em, 1,
            "the gap is rounded up to a whole em, not closed to nothing");
    }

    // ---------------------------------------------------------------- helpers

    private string Redact(string line, string next, string secret)
    {
        var content = $"BT /F1 1 Tf {line} (Name: {Escape(secret)} Ref.) Tj ET\nBT /F1 1 Tf {next} (Next line kept) Tj ET\n";
        byte[] saved;
        using (var doc = PdfDocument.Open(Fixture(content)))
        {
            doc.RedactText(secret, RedactionOptions.Default with { Width = WidthPolicy.FixedMarker })
                .VerifiedRemovals.Should().Be(1);
            saved = doc.SaveToBytes();
        }
        Excise.TestSupport.SavedPdfLeakScanner.FindTerm(saved, secret).Should().BeEmpty();
        var path = WriteTemp(saved);
        (MutoolTextExtractor.ExtractPage(path, 1) ?? "").Should().NotContain(secret);
        return path;
    }

    private static List<PdfRectangle> Markers(byte[] saved)
    {
        using var doc = PdfDocument.Open(saved);
        return doc.GetPage(1).GetContentStream().Operators
            .Where(op => op.Name is "f" or "F" && op.BoundingBox is not null)
            .Select(op => op.BoundingBox!.Value.Normalize())
            .ToList();
    }

    private static readonly Regex CharTagRe = new("<char\\b(?<a>[^>]*)>");
    private static readonly Regex AttributeRe = new("\\b(?<n>quad|c)=\"(?<v>[^\"]*)\"");

    /// <summary>Every non-space glyph's cell in page space (y up), from mutool's stext quads.</summary>
    private static List<(string Char, PdfRectangle Box)> Cells(string path)
    {
        var outPath = Path.Combine(Excise.Core.IO.PrivateTemp.Root, $"excise-turned-{Guid.NewGuid():N}.xml");
        var xml = ReferenceProcess.RunToTextFile("mutool",
            new[] { "draw", "-o", outPath, "-F", "stext", path, "1" }, outPath, 60_000);
        xml.Should().NotBeNull();
        var cells = new List<(string, PdfRectangle)>();
        foreach (Match tag in CharTagRe.Matches(xml!))
        {
            var a = AttributeRe.Matches(tag.Groups["a"].Value).ToDictionary(m => m.Groups["n"].Value, m => m.Groups["v"].Value);
            if (!a.TryGetValue("quad", out var quad) || !a.TryGetValue("c", out var c) || c == " ") continue;
            var q = quad.Split(' ').Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            var xs = new[] { q[0], q[2], q[4], q[6] };
            var ys = new[] { q[1], q[3], q[5], q[7] }.Select(y => 792 - y).ToArray();
            cells.Add((c, new PdfRectangle(xs.Min(), ys.Min(), xs.Max(), ys.Max())));
        }
        return cells;
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    private static double Overlap(PdfRectangle a, PdfRectangle b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        var h = Math.Min(a.Top, b.Top) - Math.Max(a.Bottom, b.Bottom);
        return w > 0 && h > 0 ? Math.Min(w, h) : 0;
    }

    private static double Distance(PdfRectangle a, PdfRectangle b)
    {
        var dx = Math.Max(0, Math.Max(a.Left - b.Right, b.Left - a.Right));
        var dy = Math.Max(0, Math.Max(a.Bottom - b.Top, b.Bottom - a.Top));
        return Math.Max(dx, dy);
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

    private readonly List<string> _temp = new();

    private string WriteTemp(byte[] bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-turned-{Guid.NewGuid():N}.pdf");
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

    private static byte[] Fixture(string content, double pageWidth = 600)
    {
        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {pageWidth.ToString(CultureInfo.InvariantCulture)} 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {Encoding.Latin1.GetByteCount(content)} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        using var ms = new MemoryStream();
        void Write(string value) => ms.Write(Encoding.Latin1.GetBytes(value));
        Write("%PDF-1.7\n");
        var offsets = new long[bodies.Length + 1];
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets[i + 1] = ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        var xref = ms.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Length; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Root 1 0 R /Size {bodies.Length + 1} >>\nstartxref\n{xref}\n%%EOF");
        return ms.ToArray();
    }
}
