using AwesomeAssertions;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Visual.ExtendedMarkedContentViewTests;

namespace Excise.Rendering.Tests.Visual;

/// <summary>
/// #2088 against independent viewers. On the stray-EMC fixture the default view must match
/// Poppler (pdftocairo, the §14.6 reading) row for row, and the extended view must match MuPDF
/// row for row. On the unclosed-BDC fixture the two readings disagree the other way round
/// (PAGESECRET: Poppler paints it, MuPDF does not), so the extended view is a superset of each
/// and is checked against the pair: it paints a row exactly when either tool does.
/// The CMYK-group fixture (#2267) is also checked against Ghostscript, the other one-stack viewer.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class ExtendedMarkedContentOracleTests
{
    public static TheoryData<string, string> StrayEmcRows()
    {
        var rows = new TheoryData<string, string>();
        foreach (var fixture in new[] { "stray EMC", "stray EMC, group form" })
            foreach (var row in UnbalancedFormMarkedContentFixtures.StrayEmcRows)
                rows.Add(fixture, row.Text);
        // #2267: the same row-for-row agreement through DeviceCMYK group child contexts.
        foreach (var row in UnbalancedFormMarkedContentFixtures.GroupCrossingRows)
            rows.Add("span crosses a CMYK group", row.Text);
        return rows;
    }

    public static TheoryData<string> UnclosedRows()
    {
        var rows = new TheoryData<string>();
        foreach (var row in UnbalancedFormMarkedContentFixtures.UnclosedHiddenSpanRows)
            rows.Add(row.Text);
        return rows;
    }

    [Theory]
    [MemberData(nameof(StrayEmcRows))]
    public void DefaultView_MatchesPdftocairo_OnTheStrayEmcFixture(string fixtureName, string text)
    {
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        var (pdf, row) = Find(fixtureName, text);
        var excise = InkInRow(Render(pdf, extended: false), row.PdfY) > Painted;
        var poppler = InkInRow(ReferenceRender(pdf, p => PdftocairoReferenceRenderer.RenderPage(p, 1, Dpi)), row.PdfY) > Painted;
        excise.Should().Be(poppler, $"{fixtureName}: the default view reads '{text}' as Poppler does (§14.6)");
    }

    [Theory]
    [MemberData(nameof(StrayEmcRows))]
    public void ExtendedView_MatchesMutool_OnTheStrayEmcFixture(string fixtureName, string text)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var (pdf, row) = Find(fixtureName, text);
        var excise = InkInRow(Render(pdf, extended: true), row.PdfY) > Painted;
        var mupdf = InkInRow(ReferenceRender(pdf, p => MutoolReferenceRenderer.RenderPage(p, 1, Dpi)), row.PdfY) > Painted;
        excise.Should().Be(mupdf, $"{fixtureName}: the extended view shows '{text}' as MuPDF does");
    }

    [Theory]
    [MemberData(nameof(GroupCrossingRows))]
    public void ExtendedView_MatchesGhostscript_WhenTheSpanCrossesACmykGroup(string text)
    {
        OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "Ghostscript not installed");
        var (pdf, row) = Find("span crosses a CMYK group", text);
        var excise = InkInRow(Render(pdf, extended: true), row.PdfY) > Painted;
        var gs = InkInRow(ReferenceRender(pdf, p => GhostscriptReferenceRenderer.RenderPage(p, 1, Dpi)), row.PdfY) > Painted;
        excise.Should().Be(gs, $"the extended view shows '{text}' as Ghostscript does");
    }

    public static TheoryData<string> GroupCrossingRows()
    {
        var rows = new TheoryData<string>();
        foreach (var row in UnbalancedFormMarkedContentFixtures.GroupCrossingRows)
            rows.Add(row.Text);
        return rows;
    }

    [Theory]
    [MemberData(nameof(UnclosedRows))]
    public void ExtendedView_PaintsARow_ExactlyWhenPdftocairoOrMutoolPaintsIt(string text)
    {
        OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        var (pdf, row) = Find("unclosed hidden BDC", text);
        var excise = InkInRow(Render(pdf, extended: true), row.PdfY) > Painted;
        var poppler = InkInRow(ReferenceRender(pdf, p => PdftocairoReferenceRenderer.RenderPage(p, 1, Dpi)), row.PdfY) > Painted;
        var mupdf = InkInRow(ReferenceRender(pdf, p => MutoolReferenceRenderer.RenderPage(p, 1, Dpi)), row.PdfY) > Painted;
        excise.Should().Be(poppler || mupdf,
            $"'{text}': pdftocairo {(poppler ? "paints" : "hides")} it, mutool {(mupdf ? "paints" : "hides")} it");
    }

    private static SKBitmap ReferenceRender(byte[] pdf, Func<string, SKBitmap?> render)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-2088-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, pdf);
        try
        {
            return render(path) ?? throw new InvalidOperationException("the reference renderer produced no page");
        }
        finally { File.Delete(path); }
    }
}
