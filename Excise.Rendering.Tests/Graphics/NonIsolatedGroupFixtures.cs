using Excise.Core.Document;
using Excise.TestSupport;
using SkiaSharp;

namespace Excise.Rendering.Tests.Graphics;

/// <summary>
/// #2234 fixtures: transparency groups whose objects use <c>/BM /Multiply</c>,
/// so whether the group sees its backdrop is visible in one pixel. 200x100 pt
/// pages rendered at 72 dpi, so a device pixel is (x, 100 - PDF y).
/// </summary>
public static class NonIsolatedGroupFixtures
{
    public const int Dpi = 72;

    /// <summary>Over the black "text" bar (PDF y 45..65) and under the group's rect (y 40..70).</summary>
    public static readonly SKPointI OverText = new(100, 45);

    /// <summary>Under the group's rect only (PDF y 68): no backdrop ink.</summary>
    public static readonly SKPointI GroupOnly = new(100, 32);

    /// <summary>In the left half of the nested fixtures, over the grey page wash.</summary>
    public static readonly SKPointI NestedOverWash = new(50, 45);

    /// <summary>In the nested fixtures, on the red bar past the inner group's rect: backdrop only.</summary>
    public static readonly SKPointI NestedBackdropOnly = new(170, 45);

    public enum Isolation
    {
        /// <summary>No <c>/I</c> key: §11.6.6 Table 145 default, non-isolated.</summary>
        Omitted,
        False,
        True,
    }

    public enum Invocation
    {
        /// <summary><c>/F Do</c> from the page content.</summary>
        Page,

        /// <summary>A Highlight annotation whose <c>/AP /N</c> invokes the group form (issue13242's shape).</summary>
        AnnotationAppearance,

        /// <summary>A Highlight annotation whose <c>/AP /N</c> IS the group form (§12.5.5: the appearance is a form XObject, so its <c>/Group</c> applies).</summary>
        AnnotationAppearanceIsGroup,
    }

    /// <summary>
    /// Black bar, then a group form painting a yellow rect with <c>/BM /Multiply</c>.
    /// <paramref name="groupAlpha"/> sets <c>/ca</c> on the INVOCATION (the group's
    /// composite, §11.6.6), not inside it. <paramref name="knockout"/> adds <c>/K true</c>.
    /// </summary>
    public static byte[] MultiplyHighlight(
        Isolation isolation,
        Invocation invocation = Invocation.Page,
        double? groupAlpha = null,
        bool knockout = false)
    {
        var group = "/Group << /Type /Group /S /Transparency"
            + isolation switch
            {
                Isolation.False => " /I false",
                Isolation.True => " /I true",
                _ => "",
            }
            + (knockout ? " /K true" : "")
            + " >>";
        const string groupContent = "/G gs 1 1 0 rg 20 40 160 30 re f";
        const string backdrop = "0 0 0 rg 20 45 160 20 re f";
        var invoke = (groupAlpha is null ? "" : "/A gs ") + "/F Do";
        var alpha = (groupAlpha ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            invocation == Invocation.Page
                ? "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                    + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /A 6 0 R >> >> >>"
                : "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R /Annots [8 0 R] >>",
            RawPdf.Stream(invocation == Invocation.Page ? backdrop + " " + invoke : backdrop),
            "<< /Type /ExtGState /BM /Multiply >>",
            $"<< /Type /ExtGState /ca {alpha} >>",
            RawPdf.Stream(groupContent, $"/Type /XObject /Subtype /Form /BBox [0 0 200 100] {group} "
                + "/Resources << /ExtGState << /G 5 0 R >> >>"),
            "<< /Type /Annot /Subtype /Highlight /Rect [0 0 200 100] "
                + "/QuadPoints [20 70 180 70 20 40 180 40] /C [1 1 0] /AP << /N "
                + (invocation == Invocation.AnnotationAppearanceIsGroup ? "7" : "9") + " 0 R >> >>",
            RawPdf.Stream(invoke, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /A 6 0 R >> >>"),
        };
        return RawPdf.FromObjects(objects);
    }

    public enum NestedInvocation
    {
        /// <summary>Inner group invoked Normal, alpha 1, no mask (tier 1: drawn straight onto the backdrop).</summary>
        Plain,

        /// <summary>Inner group invoked with <c>/ca 0.5</c> (tier 2: seeded layer, lerp composite).</summary>
        HalfAlpha,

        /// <summary>Inner group invoked under a <c>/Luminosity</c> soft mask (seeded soft-mask layer).</summary>
        SoftMask,
    }

    /// <summary>
    /// A grey wash on the left half of the page, then an ISOLATED outer group
    /// that paints a red bar (at <c>/ca 0.5</c> when <paramref name="partialBackdrop"/>,
    /// so the inner group's backdrop has alpha 0.5) and invokes a NON-isolated
    /// inner group (no <c>/I</c>) whose blue rect uses <c>/BM /Multiply</c>.
    /// The inner group's backdrop is the outer group's layer, not the page.
    /// </summary>
    public static byte[] NestedInIsolatedGroup(NestedInvocation inner, bool partialBackdrop)
    {
        // x 20..150: the red bar (x 20..180) runs past it, so NestedBackdropOnly
        // samples the enclosing group's backdrop where the inner group paints nothing.
        const string innerContent = "/G gs 0 0 1 rg 20 40 130 30 re f";
        // The red bar is in its own q/Q so its /ca does not reach the inner invocation.
        var outerContent = "q q " + (partialBackdrop ? "/H gs " : "") + "1 0 0 rg 20 45 160 20 re f Q "
            + inner switch
            {
                NestedInvocation.HalfAlpha => "/A gs ",
                NestedInvocation.SoftMask => "/M gs ",
                _ => "",
            }
            + "/F Do Q";
        const string mask = "0.5 g 0 0 200 100 re f";

        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /O 10 0 R >> >> >>",
            RawPdf.Stream("0.5 0.5 0.5 rg 0 0 100 100 re f /O Do"),
            "<< /Type /ExtGState /BM /Multiply >>",
            "<< /Type /ExtGState /ca 0.5 >>",
            RawPdf.Stream(innerContent, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /G 5 0 R >> >>"),
            RawPdf.Stream(mask, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] "
                + "/Group << /S /Transparency /CS /DeviceGray >>"),
            "<< /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >>",
            RawPdf.Stream(outerContent, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency /I true >> "
                + "/Resources << /XObject << /F 7 0 R >> "
                + "/ExtGState << /A 6 0 R /H 6 0 R /M 9 0 R >> >>"),
        };
        return RawPdf.FromObjects(objects);
    }

    /// <summary>
    /// #2243, page-level form of <see cref="NestedInIsolatedGroup"/> with a soft
    /// mask over a partial backdrop: the page paints a red bar at <c>/ca 0.5</c>
    /// (the page group's backdrop is transparent, so a0 = 0.5 there), then
    /// invokes the same NON-isolated group (blue rect x 20..150, <c>/BM /Multiply</c>)
    /// under a 0.5 <c>/Luminosity</c> soft mask. The bar runs on to x 180, so
    /// <see cref="NestedBackdropOnly"/> is backdrop the group never paints.
    ///
    /// <para><paramref name="lightenOverOpaque"/> swaps in an OPAQUE black bar and
    /// a plain white rect, so L − B is positive in colour where the alpha does not
    /// change: the lerp must be able to lighten its backdrop, not only darken it.</para>
    /// </summary>
    public static byte[] PageLevelSoftMaskOverPartialBackdrop(bool lightenOverOpaque = false)
    {
        var groupContent = lightenOverOpaque
            ? "1 1 1 rg 20 40 130 30 re f"
            : "/G gs 0 0 1 rg 20 40 130 30 re f";
        var bar = lightenOverOpaque
            ? "q 0 0 0 rg 20 45 160 20 re f Q"
            : "q /H gs 1 0 0 rg 20 45 160 20 re f Q";
        const string mask = "0.5 g 0 0 200 100 re f";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /H 6 0 R /M 9 0 R >> >> >>",
            RawPdf.Stream(bar + " /M gs /F Do"),
            "<< /Type /ExtGState /BM /Multiply >>",
            "<< /Type /ExtGState /ca 0.5 >>",
            RawPdf.Stream(groupContent, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /G 5 0 R >> >>"),
            RawPdf.Stream(mask, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] "
                + "/Group << /S /Transparency /CS /DeviceGray >>"),
            "<< /Type /ExtGState /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >>",
        };
        return RawPdf.FromObjects(objects);
    }

    /// <summary>
    /// A yellow page with a mid-grey bar, then a NON-isolated group invoked with
    /// <c>/BM /Multiply</c> under a 0.5 <c>/Luminosity</c> soft mask. The group
    /// paints a blue rect (x 20..150) at <c>/ca 0.5</c> (<paramref name="screenInside"/>
    /// false) or opaque with <c>/BM /Screen</c> (true). The grey bar runs on to
    /// x 180, so <see cref="NestedBackdropOnly"/> is grey the group never paints.
    /// </summary>
    public static byte[] SoftMaskedGroupUnderMultiply(bool screenInside)
    {
        const string groupContent = "/G gs 0 0 1 rg 20 40 130 30 re f";
        const string mask = "0.5 g 0 0 200 100 re f";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /M 6 0 R >> >> >>",
            RawPdf.Stream("1 1 0 rg 0 0 200 100 re f 0.5 0.5 0.5 rg 20 45 160 20 re f /M gs /F Do"),
            screenInside ? "<< /Type /ExtGState /BM /Screen >>" : "<< /Type /ExtGState /ca 0.5 >>",
            "<< /Type /ExtGState /BM /Multiply /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >>",
            RawPdf.Stream(groupContent, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /G 5 0 R >> >>"),
            RawPdf.Stream(mask, "/Type /XObject /Subtype /Form /BBox [0 0 200 100] "
                + "/Group << /S /Transparency /CS /DeviceGray >>"),
        };
        return RawPdf.FromObjects(objects);
    }

    /// <summary>
    /// #2244: a NON-isolated group invoked with a non-Normal /BM whose contents
    /// blend too. Like <see cref="SoftMaskedGroupUnderMultiply"/> (yellow page,
    /// grey bar to x 180, blue rect x 20..150 inside the group), with the
    /// invocation's ExtGState and the group's own ExtGState given in full.
    /// <paramref name="nested"/> draws it inside an isolated group whose
    /// backdrop is a red wash at /ca 0.5 (partial alpha), so the group's
    /// backdrop alpha is below one; then the page is only yellow and
    /// <see cref="GroupOnly"/> reads the composite over that half-red wash.
    /// </summary>
    public static byte[] GroupUnderBlendWithBlendInside(string invocationGs, string insideGs, bool nested = false)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /F 7 0 R /W 9 0 R >> /ExtGState << /M 6 0 R >> >> >>",
            RawPdf.Stream(nested
                ? "1 1 0 rg 0 0 200 100 re f /W Do"
                : "1 1 0 rg 0 0 200 100 re f 0.5 0.5 0.5 rg 20 45 160 20 re f /M gs /F Do"),
            insideGs,
            invocationGs,
            RawPdf.Stream("/G gs 0 0 1 rg 20 40 130 30 re f", "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> "
                + "/Resources << /ExtGState << /G 5 0 R >> >>"),
            RawPdf.Stream("0.5 g 0 0 200 100 re f", "/Type /XObject /Subtype /Form /BBox [0 0 200 100] "
                + "/Group << /S /Transparency /CS /DeviceGray >>"),
            RawPdf.Stream("q /H gs 1 0 0 rg 0 0 200 100 re f Q 0.5 0.5 0.5 rg 20 45 160 20 re f /M gs /F Do", "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency /I true >> "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /M 6 0 R /H 10 0 R >> >>"),
            "<< /Type /ExtGState /ca 0.5 >>",
        };
        return RawPdf.FromObjects(objects);
    }

    /// <summary>
    /// #2244: <paramref name="depth"/> non-isolated groups, each invoked with
    /// /BM /Multiply from the one before, each painting a /BM /Screen blue rect
    /// and an orange square, over a grey page. Every level's Screen must see
    /// the levels under it, and the alpha-only pass that each level runs does
    /// not recurse into the exact composite.
    /// </summary>
    public static byte[] NestedBlendGroups(int depth)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 100] /Contents 4 0 R "
                + "/Resources << /XObject << /F 7 0 R >> /ExtGState << /M 5 0 R >> >> >>",
            RawPdf.Stream("0.5 0.5 0.5 rg 0 0 200 100 re f /M gs /F Do"),
            "<< /Type /ExtGState /BM /Multiply >>",
            "<< /Type /ExtGState /BM /Screen >>",
        };
        for (var i = 0; i < depth; i++)
        {
            var last = i == depth - 1;
            objects.Add(RawPdf.Stream("/S gs 0.2 0.2 0.8 rg 20 20 160 60 re f 0.9 0.4 0.1 rg 40 30 30 40 re f"
                    + (last ? "" : " /M gs /F Do"), "/Type /XObject /Subtype /Form /BBox [0 0 200 100] /Group << /S /Transparency >> /Resources << "
                    + (last ? "" : $"/XObject << /F {8 + i} 0 R >> ") + "/ExtGState << /M 5 0 R /S 6 0 R >> >>"));
        }

        return RawPdf.FromObjects(objects);
    }

    /// <summary>The luminosity mask of value 0.5 that <see cref="GroupUnderBlendWithBlendInside"/> can name as /G 8 0 R.</summary>
    public const string MultiplyWithHalfMask =
        "<< /Type /ExtGState /BM /Multiply /SMask << /Type /Mask /S /Luminosity /G 8 0 R >> >>";

    public static SKBitmap RenderWithExcise(byte[] pdf)
    {
        using var doc = PdfDocument.Open(pdf);
        return new SkiaRenderer().RenderPage(doc.GetPage(1),
            new RenderOptions { Dpi = Dpi, AntiAlias = false, BackgroundColor = SKColors.White });
    }

}
