using AwesomeAssertions;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.NonIsolatedGroupFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2234 — ISO 32000-2 §11.6.6 / §11.4.4: a transparency group is isolated only
/// when it says <c>/I true</c>; otherwise its objects composite onto the
/// group's backdrop and a blend mode inside sees that backdrop. Every expected
/// value here is worked from the clause's formulas (shown per test), not from
/// excise; <see cref="NonIsolatedGroupOracleTests"/> checks the same fixtures
/// against MuPDF and Ghostscript.
///
/// <para>Multiply is the discriminating blend: black x yellow = black, so a
/// group that sees the black "text" darkens it, and an isolated group (which
/// sees nothing) paints yellow over it — pdf.js issue13242's highlight, where
/// excise hid the text it highlighted.</para>
/// </summary>
[Trait("Kind", "Unit")]
public sealed class NonIsolatedGroupCompositingTests
{
    private const int Tolerance = 3;

    /// <summary>
    /// <c>/I</c> omitted (the spec default, CLAUDE.md rule 7) and <c>/I false</c>,
    /// drawn from page content and as a highlight's appearance stream. The group
    /// is non-isolated and composited Normal at alpha 1 with no mask, so by
    /// §11.4.4 NOTE 5 it is transparent to grouping: Multiply(black, yellow) =
    /// black over the text, and yellow over blank page.
    /// </summary>
    [Theory]
    [InlineData(Isolation.Omitted, Invocation.Page)]
    [InlineData(Isolation.False, Invocation.Page)]
    [InlineData(Isolation.Omitted, Invocation.AnnotationAppearance)]
    [InlineData(Isolation.False, Invocation.AnnotationAppearance)]
    [InlineData(Isolation.Omitted, Invocation.AnnotationAppearanceIsGroup)]
    public void NonIsolatedGroup_MultiplyActsOnTheBackdrop(Isolation isolation, Invocation invocation)
    {
        using var page = RenderWithExcise(MultiplyHighlight(isolation, invocation));

        AssertPixel(page, OverText, new SKColor(0, 0, 0),
            $"a non-isolated group (/I {isolation}, {invocation}) blends with the backdrop: "
            + "Multiply(black, yellow) = black, so the highlighted text stays visible (#2234)");
        AssertPixel(page, GroupOnly, new SKColor(255, 255, 0),
            "and over blank page the highlight is still yellow, so the check is not vacuous");
    }

    /// <summary>
    /// <c>/I true</c>: the group's objects composite onto a transparent backdrop
    /// (§11.4.5), Multiply against nothing is the source colour, and the finished
    /// yellow group is then composited Normal over the text.
    /// </summary>
    [Theory]
    [InlineData(Invocation.Page)]
    [InlineData(Invocation.AnnotationAppearance)]
    [InlineData(Invocation.AnnotationAppearanceIsGroup)]
    public void IsolatedGroup_MultiplySeesNoBackdrop(Invocation invocation)
    {
        using var page = RenderWithExcise(MultiplyHighlight(Isolation.True, invocation));

        AssertPixel(page, OverText, new SKColor(255, 255, 0),
            $"an isolated group ({invocation}) must not blend with the page: it covers the text in yellow");
    }

    /// <summary>
    /// Group invoked with <c>/ca 0.5</c>. Over the text: the group accumulates
    /// Multiply(black, yellow) = black onto the opaque black backdrop, removal
    /// leaves black, and black composited at 0.5 over black is black. An
    /// isolated rendering composites yellow at 0.5 over black: (128, 128, 0).
    /// Over blank page (the page group's backdrop is transparent, §11.4.7) the
    /// group is yellow at 0.5 over white paper: (255, 255, 128).
    /// </summary>
    [Fact]
    public void NonIsolatedGroupAtHalfAlpha_StillBlendsWithTheBackdrop()
    {
        using var page = RenderWithExcise(MultiplyHighlight(Isolation.Omitted, groupAlpha: 0.5));

        AssertPixel(page, OverText, new SKColor(0, 0, 0),
            "a /ca 0.5 non-isolated Multiply group over black stays black, not (128, 128, 0)");
        AssertPixel(page, GroupOnly, new SKColor(255, 255, 128),
            "over blank page it is yellow at half alpha over white");
    }

    /// <summary>
    /// The inner group's backdrop is the enclosing ISOLATED group's layer, not
    /// the page: a red bar, opaque (a0 = 1) or at <c>/ca 0.5</c> (a0 = 0.5),
    /// over a grey (0.5) page wash. The inner group paints blue with Multiply;
    /// Multiply(red, blue) = black.
    ///
    /// <para>Worked (premultiplied, then the outer group over the grey page):
    /// <list type="bullet">
    /// <item>Plain, a0 = 1: black.</item>
    /// <item>Plain, a0 = 0.5: §11.4.4 with as = 1 gives
    ///   (1 - a0)·blue + a0·black = (0, 0, 0.5) at alpha 1 → (0, 0, 128).</item>
    /// <item>/ca 0.5, a0 = 1: (1 - 0.5)·red + 0.5·black → (128, 0, 0).</item>
    /// <item>/ca 0.5, a0 = 0.5: 0.5·(0.5, 0, 0) + 0.5·(0, 0, 0.5) = (0.25, 0, 0.25)
    ///   at alpha 0.75, over grey 0.5 → (0.375, 0.125, 0.375) = (96, 32, 96).</item>
    /// <item>Soft mask 0.5: the same composites with the mask in place of
    ///   <c>/ca</c>, so the same two values.</item>
    /// </list>
    /// An isolated inner group, or one seeded from the PAGE rather than the
    /// enclosing layer (the pre-#2234 soft-mask seed), reads blue in every row.</para>
    /// </summary>
    [Theory]
    [InlineData(NestedInvocation.Plain, false, 0, 0, 0)]
    [InlineData(NestedInvocation.Plain, true, 0, 0, 128)]
    [InlineData(NestedInvocation.HalfAlpha, false, 128, 0, 0)]
    [InlineData(NestedInvocation.HalfAlpha, true, 96, 32, 96)]
    [InlineData(NestedInvocation.SoftMask, false, 128, 0, 0)]
    [InlineData(NestedInvocation.SoftMask, true, 96, 32, 96)]
    public void NestedNonIsolatedGroup_BlendsWithTheEnclosingGroupNotThePage(
        NestedInvocation inner, bool partialBackdrop, byte r, byte g, byte b)
    {
        using var page = RenderWithExcise(NestedInIsolatedGroup(inner, partialBackdrop));

        AssertPixel(page, NestedOverWash, new SKColor(r, g, b),
            $"inner group {inner}, backdrop alpha {(partialBackdrop ? 0.5 : 1)}: §11.4.4 composites the "
            + "inner group onto the enclosing group's layer (#2234)");
    }

    /// <summary>
    /// Where a non-isolated group paints nothing, compositing it must leave its
    /// backdrop exactly as it was (§11.4.4: removal takes the backdrop back out
    /// before the group is composited onto it). The backdrop here is the
    /// enclosing group's red bar at alpha 0.5 over white paper: (255, 128, 128).
    /// A seeded layer composited back with plain SrcOver at <c>/ca</c> counts
    /// that backdrop again — 0.5·0.5 + 0.75·0.5 = 0.625 red, (255, 96, 96).
    ///
    /// <para>The soft-mask row is #2243: its layer was masked with DstIn and
    /// composited back with SrcOver, f·L + (1 − f·aL)·B, which at mask 0.5 gives
    /// the same (255, 96, 96).</para>
    /// </summary>
    [Theory]
    [InlineData(NestedInvocation.Plain)]
    [InlineData(NestedInvocation.HalfAlpha)]
    [InlineData(NestedInvocation.SoftMask)]
    public void NestedNonIsolatedGroup_LeavesUnpaintedPartialBackdropAlone(NestedInvocation inner)
    {
        using var page = RenderWithExcise(NestedInIsolatedGroup(inner, partialBackdrop: true));

        AssertPixel(page, NestedBackdropOnly, new SKColor(255, 128, 128),
            $"inner group {inner} paints nothing here, so the half-alpha red backdrop must be unchanged (#2234)");
    }

    /// <summary>
    /// #2243 at page level: the page group's backdrop is transparent (#890), so
    /// a red bar painted at <c>/ca 0.5</c> has a0 = 0.5. A non-isolated group
    /// under a 0.5 luminosity mask composites by §11.4.4 as B + f·(L − B), f = 0.5.
    /// <list type="bullet">
    /// <item>Past the group's rect, L = B: the bar is unchanged, (0.5, 0, 0) at
    ///   alpha 0.5 over white → (255, 128, 128). SrcOver drew (255, 96, 96).</item>
    /// <item>Over the rect, L = Multiply(red, blue) over B with as = 1 →
    ///   (0, 0, 0.5) at alpha 1; B + 0.5·(L − B) = (0.25, 0, 0.25) at alpha 0.75,
    ///   over white → (0.5, 0.25, 0.5) = (128, 64, 128).</item>
    /// </list>
    /// </summary>
    [Fact]
    public void PageLevelSoftMaskedGroup_OverPartialBackdrop_LerpsWithTheMask()
    {
        using var page = RenderWithExcise(PageLevelSoftMaskOverPartialBackdrop());

        AssertPixel(page, NestedBackdropOnly, new SKColor(255, 128, 128),
            "the group paints nothing here, so the half-alpha red bar must be unchanged (#2243)");
        AssertPixel(page, NestedOverWash, new SKColor(128, 64, 128),
            "B + 0.5·(L − B) with L = Multiply(red, blue) over the half-alpha bar (#2243)");
    }

    /// <summary>
    /// #2243, the other sign: a white rect in the soft-masked non-isolated group
    /// over an OPAQUE black bar. B + 0.5·(white − black) is mid-grey (128); the
    /// group cannot lighten its backdrop unless the per-pixel difference keeps its
    /// positive colour while the alpha stays 1. Past the rect the bar stays black.
    /// </summary>
    [Fact]
    public void PageLevelSoftMaskedGroup_LightensAnOpaqueBackdrop()
    {
        using var page = RenderWithExcise(PageLevelSoftMaskOverPartialBackdrop(lightenOverOpaque: true));

        AssertPixel(page, NestedOverWash, new SKColor(128, 128, 128),
            "black + 0.5·(white − black) (#2243)");
        AssertPixel(page, NestedBackdropOnly, new SKColor(0, 0, 0),
            "the group paints nothing here, so the black bar is unchanged (#2243)");
    }

    /// <summary>
    /// A soft-masked non-isolated group invoked with <c>/BM /Multiply</c> is
    /// composited ISOLATED (#2234): seeding its layer with the backdrop, as
    /// before, made Restore multiply the backdrop by itself across the whole
    /// masked box. Where the group paints nothing the grey must stay grey
    /// (0.5 → 128); develop drew 0.5 × 0.5 at mask 0.5 there, (96, 96, 96).
    ///
    /// <para>Where it paints blue at <c>/ca 0.5</c> (Normal inside, so isolated
    /// and non-isolated agree, §11.4.4): source alpha 0.5 × mask 0.5 = 0.25,
    /// Multiply(grey, blue) = (0, 0, 0.5), result 0.75·0.5 + 0.25·(0, 0, 0.5) =
    /// (0.375, 0.375, 0.5) → (96, 96, 128). Develop drew (80, 80, 111).</para>
    ///
    /// <para>The <c>/BM /Screen</c>-inside variant is
    /// <see cref="GroupUnderNonNormalBlend_BlendInsideSeesTheBackdrop"/>.</para>
    /// </summary>
    [Fact]
    public void SoftMaskedGroupUnderMultiply_IsCompositedIsolated()
    {
        using var normalInside = RenderWithExcise(SoftMaskedGroupUnderMultiply(screenInside: false));
        AssertPixel(normalInside, OverText, new SKColor(96, 96, 128),
            "blue at /ca 0.5 under mask 0.5, Multiply over grey (#2234)");
        AssertPixel(normalInside, NestedBackdropOnly, new SKColor(128, 128, 128),
            "where the group paints nothing the backdrop is unchanged, not multiplied by itself (#2234)");

        using var screenInside = RenderWithExcise(SoftMaskedGroupUnderMultiply(screenInside: true));
        AssertPixel(screenInside, NestedBackdropOnly, new SKColor(128, 128, 128),
            "where the group paints nothing the backdrop is unchanged, whatever blend is inside (#2234)");
    }

    /// <summary>
    /// #2244: a non-isolated group invoked with /BM /Multiply whose blue rect
    /// is itself /BM /Screen. §11.4.4: the rect screens over the group's
    /// backdrop, the backdrop is removed again, and the result multiplies onto
    /// the backdrop. Over the grey bar Screen(0.5 grey, blue) = (0.5, 0.5, 1),
    /// opaque so the removal is a no-op, and Multiply with the grey gives
    /// (0.25, 0.25, 0.5) → (64, 64, 128); under the 0.5 mask that is lerped
    /// half way from the grey, (96, 96, 128). Over the yellow page
    /// Screen(yellow, blue) = white and Multiply(yellow, white) = yellow. An
    /// isolated layer gave (0, 0, 128), (64, 64, 128) and black there: the
    /// Screen saw no backdrop. Unpainted grey stays (128, 128, 128).
    /// MuPDF and Ghostscript draw these within one level.
    /// </summary>
    [Theory]
    [InlineData(false, 64)]
    [InlineData(true, 96)]
    public void GroupUnderNonNormalBlend_BlendInsideSeesTheBackdrop(bool masked, byte overGrey)
    {
        using var page = RenderWithExcise(GroupUnderBlendWithBlendInside(
            masked ? MultiplyWithHalfMask : "<< /Type /ExtGState /BM /Multiply >>",
            "<< /Type /ExtGState /BM /Screen >>"));
        AssertPixel(page, OverText, new SKColor(overGrey, overGrey, 128),
            "Screen inside sees the grey, then the group multiplies onto it (#2244)");
        AssertPixel(page, GroupOnly, new SKColor(255, 255, 0),
            "Screen(yellow, blue) is white, which multiplies to yellow (#2244)");
        AssertPixel(page, NestedBackdropOnly, new SKColor(128, 128, 128),
            "where the group paints nothing the backdrop is unchanged (#2244)");
    }

    private static void AssertPixel(SKBitmap page, SKPointI at, SKColor expected, string because)
    {
        var actual = page.GetPixel(at.X, at.Y);
        var distance = Math.Max(Math.Abs(actual.Red - expected.Red),
            Math.Max(Math.Abs(actual.Green - expected.Green), Math.Abs(actual.Blue - expected.Blue)));
        distance.Should().BeLessThanOrEqualTo(Tolerance,
            $"pixel {at} is {actual}, expected {expected}: {because}");
    }
}
