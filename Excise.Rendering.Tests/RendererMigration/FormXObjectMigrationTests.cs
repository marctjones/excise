using AwesomeAssertions;
using SkiaSharp;
using static Excise.Rendering.Tests.RendererMigration.MigrationFixture;

namespace Excise.Rendering.Tests.RendererMigration;

/// <summary>
/// Form XObjects (ISO 32000-2 §8.10) and transparency groups (§11.6.6) as
/// they look on the page, for #2386 step 5 (form <c>Do</c> through
/// <c>RunNested</c>) and step 6 (one graphics state). Colours are computed
/// from the compositing equations over a white page.
/// </summary>
[Trait("Kind", "Unit")]
public class FormXObjectMigrationTests
{
    private static void Near(SKColor c, int r, int g, int b, string what, int tolerance = 6)
    {
        ((int)c.Red).Should().BeInRange(r - tolerance, r + tolerance, $"{what}: red of {c}");
        ((int)c.Green).Should().BeInRange(g - tolerance, g + tolerance, $"{what}: green of {c}");
        ((int)c.Blue).Should().BeInRange(b - tolerance, b + tolerance, $"{what}: blue of {c}");
    }

    private static byte[] WithForm(string formContent, string pageContent, string formExtra = "",
        string bbox = "0 0 100 100", string pageResources = "")
    {
        var f = new MigrationFixture();
        var form = f.AddForm(bbox, formContent, formExtra);
        return f.Build($"/XObject << /Fm {form} 0 R >> {pageResources}", pageContent);
    }

    [Fact]
    public void FormMatrixAndBBox_PlaceAndClipTheForm()
    {
        // Form space → user space by /Matrix then the CTM; /BBox clips in form space.
        using var bmp = Render(WithForm("1 0 0 rg -50 -50 300 300 re f", "q 1 0 0 1 20 30 cm /Fm Do Q",
            formExtra: "/Matrix [0.5 0 0 0.5 10 10]"));
        // BBox 0..100 → 0..50 scaled, +10 matrix, +20/30 CTM: x 30..80, y 40..90.
        var b = Ink.Bounds(bmp, Ink.IsRed)!.Value;
        b.Left.Should().BeApproximately(30, 1);
        b.Right.Should().BeApproximately(80, 1);
        b.Bottom.Should().BeApproximately(40, 1);
        b.Top.Should().BeApproximately(90, 1);
    }

    [Fact]
    public void FormExecution_IsBracketedByAnImplicitSaveRestore()
    {
        // §8.10.1: the form's colour, CTM, line width and clip do not survive Do,
        // even when the form leaves a q unbalanced or pops more than it pushed.
        using var bmp = Render(WithForm("Q Q 0 0 1 rg 5 0 0 5 0 0 cm 0 0 10 10 re W n q 0 1 0 rg",
            "1 0 0 rg /Fm Do 120 120 40 40 re f"));
        Ink.IsRed(Ink.At(bmp, 140, 140)).Should().BeTrue("the page's red fill colour, CTM and clip survive the form");
    }

    [Fact]
    public void FormText_UsesTheFormFont_AndPageTextAfterDoUsesThePageFont()
    {
        // The form sets F2 (a Type 3 box font with 2000 advance); after Do the
        // page's own Tf, set before Do, is the font again (#986).
        var f = new MigrationFixture();
        var narrow = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        var wide = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 3000.0 });
        var form = f.AddForm("0 0 200 200", "BT /F2 10 Tf 20 20 Td (AA) Tj ET");
        using var bmp = Render(f.Build($"/Font << /F1 {narrow} 0 R /F2 {wide} 0 R >> /XObject << /Fm {form} 0 R >>",
            "BT /F1 10 Tf 20 100 Td ET /Fm Do BT 20 100 Td (AA) Tj ET"));
        // Form text: glyphs at 20 and 50; page text: glyphs at 20 and 30 (touching).
        Ink.RunStarts(bmp, 25).Should().Equal(20, 50);
        Ink.RunStarts(bmp, 105).Should().Equal(20);
        Ink.IsInk(Ink.At(bmp, 39, 105)).Should().BeTrue();
        Ink.IsInk(Ink.At(bmp, 41, 105)).Should().BeFalse("page text after Do is in the 1000-advance page font");
    }

    [Fact]
    public void FormWithoutResources_InheritsThePagesResources()
    {
        var f = new MigrationFixture();
        var font = f.AddType3Font(new[] { TextPositioningMigrationTests.Square }, new[] { 1000.0 });
        var form = f.AddForm("0 0 200 200", "BT /F1 20 Tf 50 50 Td (A) Tj ET");
        using var bmp = Render(f.Build($"/Font << /F1 {font} 0 R >> /XObject << /Fm {form} 0 R >>", "/Fm Do"));
        Ink.Count(bmp).Should().Be(400);
    }

    [Fact]
    public void NestedForms_ComposeTheirMatrices()
    {
        var f = new MigrationFixture();
        var inner = f.AddForm("0 0 10 10", "0 0 1 rg 0 0 10 10 re f");
        var outer = f.AddForm("0 0 100 100", "/In Do", $"/Matrix [2 0 0 2 0 0] /Resources << /XObject << /In {inner} 0 R >> >>");
        using var bmp = Render(f.Build($"/XObject << /Out {outer} 0 R >>", "1 0 0 1 50 50 cm /Out Do"));
        var b = Ink.Bounds(bmp, Ink.IsBlue)!.Value;
        (b.Left, b.Bottom, b.Right, b.Top).Should().Be((50.0, 50.0, 70.0, 70.0));
    }

    [Fact]
    public void SelfInvokingForm_DrawsOnceAndTerminates()
    {
        var f = new MigrationFixture();
        // Object numbers are sequential: the form will be object 4.
        var form = f.AddForm("0 0 100 100", "1 0 0 rg 10 10 20 20 re f 0.5 0 0 0.5 0 0 cm /Me Do", "/Resources << /XObject << /Me 4 0 R >> >>");
        form.Should().Be(4);
        using var bmp = Render(f.Build($"/XObject << /Fm {form} 0 R >>", "/Fm Do"));
        Ink.IsRed(Ink.At(bmp, 20, 20)).Should().BeTrue();
        Ink.IsRed(Ink.At(bmp, 10, 10)).Should().BeFalse("the recursive invocation is refused, as every reader does");
    }

    [Fact]
    public void FormWithOptionalContentOff_IsNotDrawn()
    {
        var f = new MigrationFixture();
        var ocg = f.Add("<< /Type /OCG /Name (off) >>");
        f.CatalogExtra = $"/OCProperties << /OCGs [{ocg} 0 R] /D << /OFF [{ocg} 0 R] >> >>";
        var hidden = f.AddForm("0 0 100 100", "1 0 0 rg 0 0 100 100 re f", $"/OC {ocg} 0 R");
        var shown = f.AddForm("0 0 100 100", "0 0 1 rg 0 0 100 100 re f");
        using var bmp = Render(f.Build($"/XObject << /H {hidden} 0 R /S {shown} 0 R >>",
            "/H Do q 1 0 0 1 100 100 cm /S Do Q"));
        Ink.Count(bmp, Ink.IsRed).Should().Be(0);
        Ink.Count(bmp, Ink.IsBlue).Should().Be(10000);
    }

    [Fact]
    public void FormInsideHiddenMarkedContent_IsNotDrawn_AndContentAfterEMCIs()
    {
        var f = new MigrationFixture();
        var ocg = f.Add("<< /Type /OCG /Name (off) >>");
        f.CatalogExtra = $"/OCProperties << /OCGs [{ocg} 0 R] /D << /OFF [{ocg} 0 R] >> >>";
        var form = f.AddForm("0 0 100 100", "1 0 0 rg 0 0 100 100 re f");
        var pdf = f.Build($"/XObject << /Fm {form} 0 R >> /Properties << /P {ocg} 0 R >>",
            "/OC /P BDC /Fm Do EMC 0 0 1 rg 150 150 20 20 re f");
        using var plain = Render(pdf);
        using var extended = Render(pdf, new RenderOptions { Dpi = 72, ShowExtendedOptionalContent = true });
        foreach (var bmp in new[] { plain, extended })
        {
            Ink.Count(bmp, Ink.IsRed).Should().Be(0);
            Ink.Count(bmp, Ink.IsBlue).Should().Be(400);
        }
    }

    [Fact]
    public void EmptyForm_AndAnUnknownName_DrawNothing()
    {
        var f = new MigrationFixture();
        var empty = f.AddForm("0 0 100 100", "");
        var image = f.Add("<< /Type /XObject /Subtype /PS >>", Array.Empty<byte>());
        using var bmp = Render(f.Build($"/XObject << /E {empty} 0 R /P {image} 0 R /N 99 0 R >>", "/E Do /P Do /N Do /Nope Do 1 0 0 rg 0 0 10 10 re f"));
        Ink.Count(bmp).Should().Be(100, "only the red square after the four invocations");
    }

    [Fact(Skip = "#2419: a zero-area /BBox is drawn unclipped; mutool, pdftocairo and Ghostscript draw nothing")]
    public void DegenerateBBox_ClipsTheWholeForm()
    {
        using var bmp = Render(WithForm("1 0 0 rg 0 0 100 100 re f", "/Fm Do", bbox: "0 0 100 0"));
        Ink.Count(bmp).Should().Be(0);
    }

    // ── transparency groups ────────────────────────────────────────────────

    /// <summary>Two overlapping 50%-alpha-free red and blue squares in a group.</summary>
    private const string Overlap = "1 0 0 rg 20 20 60 60 re f 0 0 1 rg 50 50 60 60 re f";

    [Theory]
    [InlineData("/Group << /S /Transparency >>")]
    [InlineData("/Group << /S /Transparency /I true >>")]
    [InlineData("/Group << /S /Transparency /K true >>")]
    [InlineData("/Group << /S /Transparency /CS /DeviceRGB /I true /K true >>")]
    public void GroupInvokedAtHalfAlpha_CompositesTheFinishedGroupOnce(string group)
    {
        // §11.6.6: the group's objects composite with each other at full
        // alpha, then the result composites at ca 0.5. So the overlap is
        // half-blue, not a mix of half-red and half-blue.
        using var bmp = Render(WithForm(Overlap, "/G gs /Fm Do", formExtra: group, bbox: "0 0 200 200",
            pageResources: "/ExtGState << /G << /ca 0.5 >> >>"));
        Near(Ink.At(bmp, 30, 30), 255, 128, 128, "red only");
        Near(Ink.At(bmp, 65, 65), 128, 128, 255, "overlap: the group's blue, once at half alpha");
        Near(Ink.At(bmp, 100, 100), 128, 128, 255, "blue only");
    }

    [Fact]
    public void NonGroupFormAtHalfAlpha_CompositesEachObjectSeparately()
    {
        // Without /Group the form is not a group (§8.10): each object takes
        // ca on its own, so the overlap is blue at half alpha over half red.
        using var bmp = Render(WithForm(Overlap, "/G gs /Fm Do", bbox: "0 0 200 200",
            pageResources: "/ExtGState << /G << /ca 0.5 >> >>"));
        Near(Ink.At(bmp, 65, 65), 128, 64, 191, "overlap");
    }

    [Theory]
    [InlineData("/Group << /S /Transparency >>", 255, 0, 0)]
    [InlineData("/Group << /S /Transparency /I true >>", 255, 0, 0)]
    public void MultiplyInsideAGroup_BlendsWithThePageOnlyWhenTheGroupIsNotIsolated(string group, int r, int g, int b)
    {
        // A green page square, then a group whose red square multiplies. A
        // non-isolated group's backdrop is the page, so red x green = black
        // where they overlap; an isolated group blends with transparent black
        // and composites as plain red (§11.4.7).
        var f = new MigrationFixture();
        var form = f.AddForm("0 0 200 200", "/M gs 1 0 0 rg 40 40 100 100 re f", group + " /Resources << /ExtGState << /M << /BM /Multiply >> >> >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {form} 0 R >>", "0 1 0 rg 20 20 60 60 re f /Fm Do"));
        var overlap = Ink.At(bmp, 60, 60);
        if (group.Contains("/I true"))
            Near(overlap, r, g, b, "isolated: plain red");
        else
            Near(overlap, 0, 0, 0, "non-isolated: red multiplied with green");
        Near(Ink.At(bmp, 120, 120), 255, 0, 0, "red over white");
    }

    [Theory]
    [InlineData("/Group << /S /Transparency >>")]
    [InlineData("/Group << /S /Transparency /I true >>")]
    public void GroupInvokedUnderMultiply_BlendsTheFinishedGroupWithThePage(string group)
    {
        // The invocation's /BM applies to the group result: yellow page
        // square, a group drawing a cyan square, invoked under Multiply →
        // green where they overlap, cyan elsewhere.
        using var bmp = Render(WithForm("0 1 1 rg 40 40 100 100 re f", "1 1 0 rg 20 20 60 60 re f /M gs /Fm Do",
            formExtra: group, bbox: "0 0 200 200", pageResources: "/ExtGState << /M << /BM /Multiply >> >>"));
        Near(Ink.At(bmp, 60, 60), 0, 255, 0, "yellow x cyan");
        Near(Ink.At(bmp, 120, 120), 0, 255, 255, "cyan x white");
        Near(Ink.At(bmp, 30, 30), 255, 255, 0, "the page square outside the group");
    }

    [Fact]
    public void NonIsolatedGroupWithBlendingContents_UnderMultiply_RemovesTheBackdropOnce()
    {
        // §11.4.4: the group's own Screen content blends with the page inside
        // the group, then the backdrop is removed and the result is
        // multiplied with the page. Grey page 0.5, group paints white with
        // Screen: inside the group 0.5 screen 1 = 1; multiplied with 0.5 = 0.5.
        using var bmp = Render(WithForm("/S gs 1 g 40 40 100 100 re f", "0.5 g 0 0 200 200 re f /M gs /Fm Do",
            formExtra: "/Group << /S /Transparency >> /Resources << /ExtGState << /S << /BM /Screen >> >> >>",
            bbox: "0 0 200 200", pageResources: "/ExtGState << /M << /BM /Multiply >> >>"));
        Near(Ink.At(bmp, 80, 80), 128, 128, 128, "white screened then multiplied with the 0.5 backdrop", 10);
        Near(Ink.At(bmp, 10, 10), 128, 128, 128, "page outside the group", 10);
    }

    [Fact]
    public void GroupInvokedUnderALuminositySoftMask_IsMaskedByTheMaskGroupsLuminance()
    {
        // The mask form paints the left half white (opaque) and leaves the
        // right half black (/BC default black → transparent).
        var f = new MigrationFixture();
        var maskForm = f.AddForm("0 0 200 200", "1 g 0 0 100 200 re f", "/Group << /S /Transparency /CS /DeviceGray >>");
        var form = f.AddForm("0 0 200 200", "0 0 1 rg 20 20 160 160 re f", "/Group << /S /Transparency /I true >>");
        using var bmp = Render(f.Build(
            $"/XObject << /Fm {form} 0 R >> /ExtGState << /SM << /SMask << /S /Luminosity /G {maskForm} 0 R >> >> >>",
            "/SM gs /Fm Do"));
        Ink.IsBlue(Ink.At(bmp, 50, 100)).Should().BeTrue("white mask: opaque");
        Ink.IsInk(Ink.At(bmp, 150, 100)).Should().BeFalse("black mask: transparent");
    }

    [Fact]
    public void GroupInvokedUnderASoftMask_AndHalfAlpha_AppliesBoth()
    {
        var f = new MigrationFixture();
        var maskForm = f.AddForm("0 0 200 200", "1 g 0 0 100 200 re f", "/Group << /S /Transparency /CS /DeviceGray >>");
        var form = f.AddForm("0 0 200 200", "1 0 0 rg 20 20 160 160 re f", "/Group << /S /Transparency >>");
        using var bmp = Render(f.Build(
            $"/XObject << /Fm {form} 0 R >> /ExtGState << /SM << /ca 0.5 /SMask << /S /Luminosity /G {maskForm} 0 R >> >> >>",
            "/SM gs /Fm Do"));
        Near(Ink.At(bmp, 50, 100), 255, 128, 128, "opaque mask at ca 0.5");
        Ink.IsInk(Ink.At(bmp, 150, 100)).Should().BeFalse();
    }

    [Theory]
    [InlineData("/Group << /S /Transparency /CS /DeviceRGB >>")]
    [InlineData("/Group << /S /Transparency >>")]
    [InlineData("/Group << /S /Transparency /CS /DeviceCMYK /I true >>")]
    public void GroupOnADeviceCmykPage_AtHalfAlpha_CompositesOnce(string group)
    {
        // A page group with /CS /DeviceCMYK sends DeviceCMYK paint straight to
        // the CMYK backdrop; a group invoked at ca 0.5 inside it must still
        // composite as one object (#1395, #1510).
        var f = new MigrationFixture();
        var form = f.AddForm("0 0 200 200", "0 1 1 0 k 20 20 60 60 re f 1 0 0 0 k 50 50 60 60 re f", group);
        var pdf = f.Build($"/XObject << /Fm {form} 0 R >> /ExtGState << /G << /ca 0.5 >> >>", "/G gs /Fm Do",
            pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>");
        using var bmp = Render(pdf);
        var red = Ink.At(bmp, 30, 30);
        var cyan = Ink.At(bmp, 100, 100);
        var overlap = Ink.At(bmp, 65, 65);
        ((int)red.Red).Should().BeGreaterThan(200, "half red over white");
        ((int)red.Green).Should().BeInRange(90, 170);
        ((int)cyan.Red).Should().BeInRange(90, 190, "half cyan over white");
        ((int)cyan.Blue).Should().BeGreaterThan(200);
        Near(overlap, cyan.Red, cyan.Green, cyan.Blue, "the overlap is the group's cyan, composited once", 12);
    }

    [Fact]
    public void GroupOnADeviceCmykPage_UnderASoftMask_IsMasked()
    {
        var f = new MigrationFixture();
        var maskForm = f.AddForm("0 0 200 200", "1 g 0 0 100 200 re f", "/Group << /S /Transparency /CS /DeviceGray >>");
        var form = f.AddForm("0 0 200 200", "0 1 1 0 k 20 20 160 160 re f", "/Group << /S /Transparency /CS /DeviceRGB >>");
        using var bmp = Render(f.Build(
            $"/XObject << /Fm {form} 0 R >> /ExtGState << /SM << /SMask << /S /Luminosity /G {maskForm} 0 R >> >> >>",
            "/SM gs /Fm Do", pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>"));
        Ink.IsRed(Ink.At(bmp, 50, 100)).Should().BeTrue();
        Ink.IsInk(Ink.At(bmp, 150, 100)).Should().BeFalse();
    }

    [Fact]
    public void GroupOnADeviceCmykPage_UnderMultiply_BlendsWithTheBackdrop()
    {
        var f = new MigrationFixture();
        var form = f.AddForm("0 0 200 200", "1 0 0 0 k 40 40 100 100 re f", "/Group << /S /Transparency /CS /DeviceRGB >>");
        using var bmp = Render(f.Build($"/XObject << /Fm {form} 0 R >> /ExtGState << /M << /BM /Multiply >> >>",
            "0 0 1 0 k 20 20 60 60 re f /M gs /Fm Do", pageExtra: "/Group << /S /Transparency /CS /DeviceCMYK >>"));
        var overlap = Ink.At(bmp, 60, 60);
        ((int)overlap.Green).Should().BeGreaterThan(100, "cyan x yellow is green");
        ((int)overlap.Red).Should().BeLessThan(80);
        ((int)overlap.Blue).Should().BeLessThan(80);
    }

    [Fact]
    public void FormWithAnAnnotationLikeGroup_AtFullAlpha_DrawsDirectly()
    {
        // The common case: a non-isolated, non-knockout group at alpha 1
        // under Normal is transparent to grouping (§11.4.4 NOTE 5).
        using var bmp = Render(WithForm(Overlap, "/Fm Do", formExtra: "/Group << /S /Transparency >>", bbox: "0 0 200 200"));
        Near(Ink.At(bmp, 30, 30), 255, 0, 0, "red");
        Near(Ink.At(bmp, 65, 65), 0, 0, 255, "blue over red");
    }
}
