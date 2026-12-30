using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;

namespace Excise.Xfa.Tests;

/// <summary>#2676: an object with <c>rotate</c> is turned counterclockwise about its anchor point, as on IRS Form 941-V.</summary>
public class XfaRotatedObjectTests
{
    private const double PageHeight = 792;

    /// <summary>The content area starts here on both axes, so a form position of 0 is this point on the page.</summary>
    private const double Origin = 18;

    /// <summary>A letter's rectangle is the font's full height, which stands a little over its line.</summary>
    private const double Overhang = 2.5;

    private static (PdfDocument Document, XfaLayoutResult Result) LayOut(string content, string layout = "position", string? data = null)
    {
        var document = PdfDocument.Open(XfaTestForms.BuildPdf(XfaTestForms.Template(content, layout), data));
        var result = document.ApplyXfaLayout(null, TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return (document, result);
    }

    private static string Label(string attributes)
        => $"<draw name=\"Form\" x=\"100pt\" y=\"200pt\" w=\"40pt\" h=\"16pt\" {attributes}>"
            + "<ui><textEdit/></ui><value><text>Form</text></value><font size=\"10pt\" typeface=\"Arial\"/></draw>";

    /// <summary>Where the label's letters are, from the top left of the content area.</summary>
    private static (double Left, double Top, double Right, double Bottom) Bounds(PdfDocument document)
    {
        var boxes = document.GetPage(1).Letters.Select(l => l.GlyphRectangle).ToList();
        boxes.Should().HaveCount(4);
        return (boxes.Min(b => Math.Min(b.Left, b.Right)) - Origin, PageHeight - boxes.Max(b => Math.Max(b.Top, b.Bottom)) - Origin,
            boxes.Max(b => Math.Max(b.Left, b.Right)) - Origin, PageHeight - boxes.Min(b => Math.Min(b.Top, b.Bottom)) - Origin);
    }

    [Theory]
    [InlineData("", 100, 200, 140, 216)]
    [InlineData("rotate=\"90\"", 100, 160, 116, 200)]
    [InlineData("rotate=\"180\"", 60, 184, 100, 200)]
    [InlineData("rotate=\"270\"", 84, 200, 100, 240)]
    [InlineData("rotate=\"-90\"", 84, 200, 100, 240)]
    [InlineData("rotate=\"90\" anchorType=\"middleCenter\"", 92, 180, 108, 220)]
    [InlineData("rotate=\"90\" anchorType=\"bottomRight\"", 84, 200, 100, 240)]
    [InlineData("rotate=\"45\"", 100, 200, 140, 216)]
    public void TheLabel_IsDrawnInsideTheBoxItIsTurnedInto(string attributes, double left, double top, double right, double bottom)
    {
        using var document = LayOut(Label(attributes)).Document;

        var bounds = Bounds(document);

        bounds.Left.Should().BeGreaterThanOrEqualTo(left - Overhang);
        bounds.Top.Should().BeGreaterThanOrEqualTo(top - Overhang);
        bounds.Right.Should().BeLessThanOrEqualTo(right + Overhang);
        bounds.Bottom.Should().BeLessThanOrEqualTo(bottom + Overhang);
        (bounds.Bottom - bounds.Top > bounds.Right - bounds.Left).Should().Be(bottom - top > right - left);
    }

    [Theory]
    [InlineData("90", true)]
    [InlineData("270", false)]
    public void TheText_RunsUpThePageAt90_AndDownAt270(string rotate, bool up)
    {
        using var document = LayOut(Label($"rotate=\"{rotate}\"")).Document;

        var letters = document.GetPage(1).Letters;
        var first = letters.Single(l => l.Value == "F").GlyphRectangle;
        var last = letters.Single(l => l.Value == "m").GlyphRectangle;

        (last.Bottom > first.Bottom).Should().Be(up);
    }

    [Fact]
    public void InAColumn_ATurnedObjectTakesTheRoomItFills()
    {
        using var document = LayOut(
            Label("rotate=\"90\"") + "<draw name=\"Next\" w=\"100pt\" h=\"16pt\"><ui><textEdit/></ui><value><text>X</text></value></draw>",
            layout: "tb").Document;

        var next = document.GetPage(1).Letters.Single(l => l.Value == "X").GlyphRectangle;

        (PageHeight - next.Top - Origin).Should().BeInRange(40 - Overhang, 56);
    }

    /// <summary>The caption is on the left of the upright field, so it is at the bottom once turned, and the answer above it.</summary>
    [Fact]
    public void ATurnedField_HasItsWidgetWhereItIsDrawn_AndShowsItsAnswer()
    {
        var (document, result) = LayOut(
            "<field name=\"Year\" x=\"100pt\" y=\"200pt\" w=\"80pt\" h=\"16pt\" rotate=\"90\"><ui><textEdit/></ui>"
                + "<caption reserve=\"30pt\"><value><text>Yr</text></value></caption></field>",
            data: XfaTestForms.Data("<Year>2012</Year>"));
        using var _ = document;

        var field = result.Fields.Single(f => f.Name == "Year");
        var rect = field.UiRect!.Value;

        rect.X.Should().BeApproximately(Origin + 100, 0.1);
        (rect.X + rect.Width).Should().BeApproximately(Origin + 116, 0.1);
        (rect.Y + rect.Height).Should().BeApproximately(PageHeight - Origin - 120, 0.1);
        rect.Y.Should().BeApproximately(PageHeight - Origin - 170, 0.1);
        document.GetAcroForm()!.FindField(field.SomPath)!.Value.Should().Be("2012");
    }
}
