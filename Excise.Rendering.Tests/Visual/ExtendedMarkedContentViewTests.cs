using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;
using static Excise.TestSupport.UnbalancedFormMarkedContentFixtures;

namespace Excise.Rendering.Tests.Visual;

/// <summary>
/// #2088: <see cref="RenderOptions.ShowExtendedOptionalContent"/> on a form XObject whose
/// marked content does not balance. Off, SkiaRenderer paints the §14.6 per-stream reading.
/// On, it paints every row that either the per-stream or the one-stack reading paints, and
/// still hides a row both readings hide. The reference viewers are checked in
/// <see cref="ExtendedMarkedContentOracleTests"/>.
/// </summary>
[Trait("Kind", "Unit")]
public sealed class ExtendedMarkedContentViewTests
{
    internal const int Dpi = 72;

    // Ink in a 12 pt row at 72 dpi: a painted row measured 132-286 in every renderer
    // (#1899), a hidden one 0.
    internal const int Painted = 50;

    public static TheoryData<string, string> Rows()
    {
        var rows = new TheoryData<string, string>();
        foreach (var (name, _, fixtureRows) in Fixtures())
            foreach (var row in fixtureRows)
                rows.Add(name, row.Text);
        return rows;
    }

    internal static IEnumerable<(string Name, byte[] Pdf, Row[] Rows)> Fixtures()
    {
        yield return ("stray EMC", StrayEmc(), StrayEmcRows);
        // The form is a transparency group: inside hidden content the extended view walks
        // it outside the group machinery, so the same rows must come out.
        yield return ("stray EMC, group form", StrayEmc(transparencyGroupForm: true), StrayEmcRows);
        yield return ("unclosed hidden BDC", UnclosedHiddenSpan(), UnclosedHiddenSpanRows);
        // #2267: DeviceCMYK groups render in a child context; the one-stack reading must
        // cross into it and back out.
        yield return ("span crosses a CMYK group", GroupCrossing(), GroupCrossingRows);
    }

    internal static (byte[] Pdf, Row Row) Find(string fixtureName, string text)
    {
        var (_, pdf, rows) = Fixtures().Single(f => f.Name == fixtureName);
        return (pdf, rows.Single(r => r.Text == text));
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void DefaultView_PaintsThePerStreamReading(string fixtureName, string text)
    {
        var (pdf, row) = Find(fixtureName, text);
        var ink = InkInRow(Render(pdf, extended: false), row.PdfY);
        (ink > Painted).Should().Be(row.PaintedPerStream,
            $"{fixtureName}: the default view follows ISO 32000-2 §14.6 for '{text}' (ink {ink})");
    }

    [Theory]
    [MemberData(nameof(Rows))]
    public void ExtendedView_PaintsWhatEitherReadingPaints(string fixtureName, string text)
    {
        var (pdf, row) = Find(fixtureName, text);
        var ink = InkInRow(Render(pdf, extended: true), row.PdfY);
        (ink > Painted).Should().Be(row.PaintedByExtendedView,
            $"{fixtureName}: the extended view paints '{text}' exactly when some reading paints it (ink {ink})");
    }

    [Fact]
    public void ExtendedView_ReturnsFromAFormThatInvokesItselfInsideHiddenContent()
    {
        // The hidden-content walk goes through RenderFormXObject, whose depth guard stops
        // the self-invocation; the text after the span still paints.
        var ink = InkInRow(Render(SelfInvokingFormInHiddenContent(), extended: true), 650);
        ink.Should().BeGreaterThan(Painted, "the render must return and paint the visible row");
    }

    [Fact]
    public void TheOptionIsOffByDefault() =>
        new RenderOptions().ShowExtendedOptionalContent.Should().BeFalse(
            "the default view is the spec reading (#2088)");

    internal static SKBitmap Render(byte[] pdf, bool extended)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, ShowExtendedOptionalContent = extended });
    }

    internal static int InkInRow(SKBitmap bitmap, double pdfY)
    {
        using (bitmap)
        {
            var scale = bitmap.Height / 792.0;
            var top = (int)((792 - pdfY - 11) * scale);
            var bottom = (int)((792 - pdfY + 3) * scale);
            var count = 0;
            for (var y = Math.Max(0, top); y < Math.Min(bitmap.Height, bottom); y++)
                for (var x = (int)(95 * scale); x < Math.Min(bitmap.Width, (int)(260 * scale)); x++)
                {
                    var p = bitmap.GetPixel(x, y);
                    if (p.Red < 128 && p.Green < 128 && p.Blue < 128) count++;
                }
            return count;
        }
    }
}
