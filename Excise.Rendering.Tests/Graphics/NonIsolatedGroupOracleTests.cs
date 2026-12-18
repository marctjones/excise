using AwesomeAssertions;
using Excise.Rendering.Differential;
using SkiaSharp;
using Xunit;
using static Excise.Rendering.Tests.Graphics.NonIsolatedGroupFixtures;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2234 — the <see cref="NonIsolatedGroupCompositingTests"/> fixtures against
/// MuPDF and Ghostscript, which must agree with each other before their answer
/// is the target. Not pdftocairo: it draws a page-level non-isolated group as
/// isolated, excise's own defect, so agreeing with it would be a warning.
///
/// <para>The highlight's <c>/I true</c> annotation row is left out on purpose:
/// Ghostscript draws a Highlight annotation's group as if non-isolated (black
/// over the text, and nothing outside the text) while MuPDF draws it isolated
/// as the spec says; the Unit test pins the spec answer.</para>
/// </summary>
[Trait("Kind", "Oracle")]
public sealed class NonIsolatedGroupOracleTests : IDisposable
{
    private const int Tolerance = 4;
    private readonly List<string> _temp = new();

    public static TheoryData<string> Fixtures() => new()
    {
        "page-omitted", "page-false", "page-true", "annot-omitted", "page-half-alpha",
        "nested-plain-opaque", "nested-plain-partial", "nested-half-opaque", "nested-half-partial",
        "nested-mask-opaque", "nested-mask-partial", "page-mask-partial", "mask-multiply-normal-inside",
        "mask-multiply-screen-inside", "multiply-screen-inside", "multiply-ca-screen-inside", "multiply-multiply-inside",
        "difference-overlay-inside", "nested-mask-multiply-screen-inside", "nested-multiply-screen-inside",
        "nested-blend-groups",
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void MatchesMuPdfAndGhostscript(string fixture)
    {
        Excise.TestSupport.OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        Excise.TestSupport.OracleTools.Require(GhostscriptReferenceRenderer.IsAvailable, "ghostscript not installed");

        var (bytes, points) = Build(fixture);
        var path = Path.Combine(Path.GetTempPath(), $"excise-2234-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        _temp.Add(path);

        using var mutool = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        using var gs = GhostscriptReferenceRenderer.RenderPage(path, 1, Dpi);
        using var excise = RenderWithExcise(bytes);
        mutool.Should().NotBeNull();
        gs.Should().NotBeNull();

        foreach (var at in points)
        {
            var m = mutool!.GetPixel(at.X, at.Y);
            var g = gs!.GetPixel(at.X, at.Y);
            Distance(m, g).Should().BeLessThanOrEqualTo(Tolerance,
                $"{fixture} at {at}: MuPDF {m} and Ghostscript {g} must agree before they are the target");
            var e = excise.GetPixel(at.X, at.Y);
            Distance(e, m).Should().BeLessThanOrEqualTo(Tolerance,
                $"{fixture} at {at}: excise {e}, MuPDF {m}, Ghostscript {g} (#2234)");
        }
    }

    private static (byte[] Pdf, SKPointI[] Points) Build(string fixture) => fixture switch
    {
        "page-omitted" => (MultiplyHighlight(Isolation.Omitted), [OverText, GroupOnly]),
        "page-false" => (MultiplyHighlight(Isolation.False), [OverText, GroupOnly]),
        "page-true" => (MultiplyHighlight(Isolation.True), [OverText, GroupOnly]),
        // Over the text only: Ghostscript does not paint this Highlight outside it.
        "annot-omitted" => (MultiplyHighlight(Isolation.Omitted, Invocation.AnnotationAppearance), [OverText]),
        "page-half-alpha" => (MultiplyHighlight(Isolation.Omitted, groupAlpha: 0.5), [OverText, GroupOnly]),
        "nested-plain-opaque" => (NestedInIsolatedGroup(NestedInvocation.Plain, false), [NestedOverWash]),
        "nested-plain-partial" => (NestedInIsolatedGroup(NestedInvocation.Plain, true), [NestedOverWash, NestedBackdropOnly]),
        "nested-half-opaque" => (NestedInIsolatedGroup(NestedInvocation.HalfAlpha, false), [NestedOverWash]),
        "nested-half-partial" => (NestedInIsolatedGroup(NestedInvocation.HalfAlpha, true), [NestedOverWash, NestedBackdropOnly]),
        "nested-mask-opaque" => (NestedInIsolatedGroup(NestedInvocation.SoftMask, false), [NestedOverWash]),
        // NestedBackdropOnly here and in page-mask-partial is #2243: excise
        // (255, 96, 96), MuPDF and Ghostscript about (255, 128, 128).
        "nested-mask-partial" => (NestedInIsolatedGroup(NestedInvocation.SoftMask, true), [NestedOverWash, NestedBackdropOnly]),
        "page-mask-partial" => (PageLevelSoftMaskOverPartialBackdrop(), [NestedOverWash, NestedBackdropOnly]),
        "mask-multiply-normal-inside" => (SoftMaskedGroupUnderMultiply(screenInside: false), [OverText, NestedBackdropOnly]),
        // #2244: a non-Normal blend inside a non-isolated group invoked with a non-Normal /BM.
        "mask-multiply-screen-inside" => (SoftMaskedGroupUnderMultiply(screenInside: true), [OverText, NestedBackdropOnly, GroupOnly]),
        "multiply-screen-inside" => (GroupUnderBlendWithBlendInside(MultiplyOnly, ScreenInside), [OverText, NestedBackdropOnly, GroupOnly]),
        "multiply-ca-screen-inside" => (GroupUnderBlendWithBlendInside("<< /Type /ExtGState /BM /Multiply /ca 0.6 >>", ScreenInside), [OverText, NestedBackdropOnly, GroupOnly]),
        "multiply-multiply-inside" => (GroupUnderBlendWithBlendInside(MultiplyOnly, "<< /Type /ExtGState /BM /Multiply /ca 0.7 >>"), [OverText, NestedBackdropOnly, GroupOnly]),
        "difference-overlay-inside" => (GroupUnderBlendWithBlendInside("<< /Type /ExtGState /BM /Difference >>", "<< /Type /ExtGState /BM /Overlay /ca 0.8 >>"), [OverText, NestedBackdropOnly, GroupOnly]),
        "nested-mask-multiply-screen-inside" => (GroupUnderBlendWithBlendInside(MultiplyWithHalfMask, ScreenInside, nested: true), [OverText, NestedBackdropOnly, GroupOnly]),
        "nested-multiply-screen-inside" => (GroupUnderBlendWithBlendInside(MultiplyOnly, ScreenInside, nested: true), [OverText, NestedBackdropOnly, GroupOnly]),
        "nested-blend-groups" => (NestedBlendGroups(4), [new SKPointI(100, 50), new SKPointI(50, 50), new SKPointI(10, 10)]),
        _ => throw new ArgumentOutOfRangeException(nameof(fixture)),
    };

    private const string MultiplyOnly = "<< /Type /ExtGState /BM /Multiply >>";
    private const string ScreenInside = "<< /Type /ExtGState /BM /Screen >>";

    private static int Distance(SKColor a, SKColor b)
        => Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));

    public void Dispose()
    {
        foreach (var p in _temp) { try { File.Delete(p); } catch { } }
        GC.SuppressFinalize(this);
    }
}
