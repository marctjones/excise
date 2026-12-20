using System;
using System.Collections.Generic;
using System.IO;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Conformance.Pdf20;

/// <summary>
/// The PDF 2.0 operator-variant conformance suite (#1709): one synthetic
/// fixture per variant in <see cref="OperatorVariantCases"/>, rendered by excise
/// and by two independent reference renderers.
///
/// <para>Each case runs three checks, in this order, and each has its own
/// outcome so a reader of the result knows which one spoke:</para>
/// <list type="number">
/// <item><b>The fixture can fail.</b> mutool must render the variant and its
/// control at least <see cref="CellGrid.ControlMargin"/> apart. If not, the case
/// is broken and the test FAILS: it would pass for a renderer that ignores the
/// variant.</item>
/// <item><b>The references agree.</b> mutool and pdftocairo must be within
/// <see cref="CellGrid.MatchTolerance"/>. If not, the case is SKIPPED with both
/// distances. There is no reference to hold excise to, and a disagreement
/// between references is not an excise bug (CLAUDE.md). The table reads the
/// row as unknown.</item>
/// <item><b>excise matches.</b> excise must be within the tolerance of mutool.
/// Because the control is twice the tolerance away, an excise that rendered the
/// control instead cannot pass.</item>
/// </list>
///
/// <para>Run by <c>scripts/build-pdf20-conformance.py</c>, which turns each
/// outcome into the render status of the variant's row in
/// <c>test-pdfs/manifests/pdf20-conformance.tsv</c>. Not in the push gate
/// (Kind=Oracle); run alone with
/// <c>--filter-class '*OperatorVariantConformanceTests'</c>.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class OperatorVariantConformanceTests : IDisposable
{
    private const int Dpi = 72;
    private readonly List<string> _temp = new();

    public static TheoryData<string> Variants()
    {
        var data = new TheoryData<string>();
        foreach (var id in OperatorVariantCases.All.Keys) data.Add(id);
        return data;
    }

    public static TheoryData<string> Probes()
    {
        var data = new TheoryData<string>();
        foreach (var id in OperatorVariantCases.Probes.Keys) data.Add(id);
        return data;
    }

    [Theory]
    [MemberData(nameof(Variants))]
    public void Variant_RendersAsTheReferenceRenderersDo(string variant) =>
        RendersAsTheReferenceRenderersDo(variant, OperatorVariantCases.All[variant], siblings: true);

    /// <summary>An operator that enumerates no values (<c>Tc</c>, <c>BT</c>,
    /// <c>h</c>, ...), under the same three checks. The generator credits the
    /// operator's own row from it.</summary>
    [Theory]
    [MemberData(nameof(Probes))]
    public void Operator_RendersAsTheReferenceRenderersDo(string probe) =>
        RendersAsTheReferenceRenderersDo(probe, OperatorVariantCases.Probes[probe], siblings: false);

    private void RendersAsTheReferenceRenderersDo(string variant, OperatorVariantCases.VariantCase c, bool siblings)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(PdftocairoReferenceRenderer.IsAvailable, "pdftocairo not installed");
        var variantPath = Write(c.Variant);
        var controlPath = Write(c.Control);

        using var mutool = MutoolReferenceRenderer.RenderPage(variantPath, 1, Dpi)
            ?? throw new InvalidOperationException($"{variant}: mutool could not render the fixture");
        using var mutoolControl = MutoolReferenceRenderer.RenderPage(controlPath, 1, Dpi)
            ?? throw new InvalidOperationException($"{variant}: mutool could not render the control");
        using var cairo = PdftocairoReferenceRenderer.RenderPage(variantPath, 1, Dpi)
            ?? throw new InvalidOperationException($"{variant}: pdftocairo could not render the fixture");

        int discrimination = CellGrid.Distance(mutool, mutoolControl);
        if (discrimination < CellGrid.ControlMargin)
            Assert.Fail($"{NonDiscriminating} {variant}: mutool renders the control {discrimination} from the " +
                        $"variant (< {CellGrid.ControlMargin}), so the case passes for a renderer that ignores it");
        if (siblings) RequireDistinctFromSiblings(variant, mutool);

        int references = CellGrid.Distance(mutool, cairo);
        Assert.SkipWhen(references > CellGrid.MatchTolerance,
            $"references disagree on {variant}: mutool vs pdftocairo {references} > {CellGrid.MatchTolerance}");

        using var excise = RenderWithExcise(variantPath);
        int distance = CellGrid.Distance(excise, mutool);
        distance.Should().BeLessThanOrEqualTo(CellGrid.MatchTolerance,
            "{0}: excise must render the variant as mutool does (control is {1} away, pdftocairo {2})",
            variant, discrimination, references);
    }

    /// <summary>The prefix of a failure that convicts the fixture, not excise.
    /// scripts/build-pdf20-conformance.py refuses to build on one.</summary>
    public const string NonDiscriminating = "NON-DISCRIMINATING FIXTURE:";

    private void RequireDistinctFromSiblings(string variant, SKBitmap mutool)
    {
        string op = variant[..variant.IndexOf(':')];
        if (!OperatorVariantCases.OperandEnumerations.Contains(op)) return;
        foreach (var (id, sibling) in OperatorVariantCases.All)
        {
            if (id == variant || !id.StartsWith(op + ":", StringComparison.Ordinal)) continue;
            using var other = MutoolReferenceRenderer.RenderPage(Write(sibling.Variant), 1, Dpi)
                ?? throw new InvalidOperationException($"{id}: mutool could not render the fixture");
            int d = CellGrid.Distance(mutool, other);
            if (d < CellGrid.ControlMargin)
                Assert.Fail($"{NonDiscriminating} {variant} renders {d} from {id} (< {CellGrid.ControlMargin}): " +
                            "an excise that drew one value as the other would pass both");
        }
    }

    private static SKBitmap RenderWithExcise(string path)
    {
        using var doc = PdfDocument.Open(path);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = true, BackgroundColor = SKColors.White });
    }

    private string Write(byte[] bytes)
    {
        var p = Path.Combine(Path.GetTempPath(), $"excise-pdf20-variant-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(p, bytes);
        _temp.Add(p);
        return p;
    }

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch (IOException) { } }
    }
}

/// <summary>
/// The suite's comparison is itself tested: it must separate a real difference
/// from anti-aliasing noise, or every verdict above is noise.
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class CellGridTests
{
    [Fact]
    public void IdenticalRendersAreZeroApart()
    {
        using var a = Square(SKColors.Blue, 40, 40, 120);
        using var b = Square(SKColors.Blue, 40, 40, 120);
        CellGrid.Distance(a, b).Should().Be(0);
    }

    [Fact]
    public void AOnePixelEdgeShiftStaysWithinTheTolerance()
    {
        using var a = Square(SKColors.Black, 40, 40, 120);
        using var b = Square(SKColors.Black, 41, 40, 120);
        CellGrid.Distance(a, b).Should().BeLessThanOrEqualTo(CellGrid.MatchTolerance,
            "a one-pixel shift is anti-aliasing or rounding, not a different rendering");
    }

    [Fact]
    public void AMissingCapOrAWrongColourIsBeyondTheControlMargin()
    {
        using var butt = Square(SKColors.Black, 40, 40, 120);
        using var capped = Square(SKColors.Black, 40, 40, 140);
        CellGrid.Distance(butt, capped).Should().BeGreaterThanOrEqualTo(CellGrid.ControlMargin);

        using var blue = Square(SKColors.Blue, 40, 40, 120);
        using var black = Square(SKColors.Black, 40, 40, 120);
        CellGrid.Distance(blue, black).Should().BeGreaterThanOrEqualTo(CellGrid.ControlMargin);
    }

    private static SKBitmap Square(SKColor colour, int x, int y, int size)
    {
        var bmp = new SKBitmap(200, 200);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = colour, IsAntialias = false };
        canvas.DrawRect(x, y, size, size, paint);
        return bmp;
    }
}
