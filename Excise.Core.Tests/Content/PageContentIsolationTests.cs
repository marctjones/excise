using System.Text;
using AwesomeAssertions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Tests.Redaction;
using Xunit;

namespace Excise.Core.Tests.Content;

/// <summary>What is added to a page lands where it was meant to, whatever the page's own content leaves on.</summary>
public class PageContentIsolationTests
{
    [Theory]
    [InlineData("0.5 0 0 0.5 0 0 cm BT /F1 24 Tf 200 1000 Td (SECRETS) Tj ET")]          // a scale
    [InlineData("1 0 0 -1 0 792 cm BT /F1 12 Tf 1 0 0 -1 100 292 Tm (SECRETS) Tj ET")]   // a flip, as Chrome leaves
    [InlineData("q 0.5 0 0 0.5 0 0 cm BT /F1 24 Tf 200 1000 Td (SECRETS) Tj ET")]        // a q never ended
    [InlineData("BT /F1 12 Tf 100 500 Td (SECRETS) Tj ET Q 0.5 0 0 0.5 0 0 cm")]         // a Q that ends nothing
    [InlineData("BT /F1 12 Tf 100 500 Td (SECRETS) Tj ET 0 0 50 50 re W n")]             // a clip
    public void BlackBoxAndDrawnText_AreInPageCoordinates(string content)
    {
        using var document = PdfDocument.Open(MarksOnOneLineTests.PdfOf(content));
        var page = document.GetPage(1);
        var area = new PdfRectangle(95, 495, 300, 515);
        page.RedactArea(area, RedactionOptions.Default);
        using (var graphics = page.GetGraphics())
            graphics.DrawString("ADDED", PdfFont.Helvetica(10), PdfBrush.Black, 40, 60);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        var operators = saved.GetPage(1).GetContentStream().Operators;
        var box = operators.Last(op => op.Name == "re" && op.Operands[0].TryGetNumber(out var x) && x == 95);
        box.BoundingBox!.Value.Normalize().Should().Be(area);
        var added = saved.GetPage(1).Letters.Where(l => "ADDED".Contains(l.Value)).ToList();
        added.Should().HaveCount(5);
        added[0].StartX.Should().BeApproximately(40, 0.01);
        added[0].StartY.Should().BeApproximately(60, 0.01);
        Balance(operators).Should().Be((0, 0));
    }

    [Theory]
    [InlineData("q 0.5 0 0 0.5 0 0 cm 0 0 9 9 re f Q")]
    [InlineData("1 0 0 rg 0 0 9 9 re f")]
    [InlineData("3 Tr 50 Tz 0 Tr 100 Tz [2] 0 d [] 0 d")]
    public void ContentThatLeavesNothingOn_IsNotTouched(string content)
    {
        using var document = PdfDocument.Open(MarksOnOneLineTests.PdfOf(content));
        PageContentIsolation.Isolate(document.GetPage(1));
        Encoding.Latin1.GetString(document.GetPage(1).GetContentStreamBytes()).Trim().Should().Be(content);
    }

    [Fact]
    public void DrawingFlushedHalfway_KeepsItsOwnState()
    {
        using var document = PdfDocument.Open(MarksOnOneLineTests.PdfOf("0.5 0 0 0.5 0 0 cm"));
        using (var graphics = document.GetPage(1).GetGraphics())
        {
            graphics.SaveState();
            graphics.DrawString("A", PdfFont.Helvetica(10), PdfBrush.Black, 40, 60);
            graphics.Flush();
            graphics.RestoreState();
        }
        Balance(document.GetPage(1).GetContentStream().Operators).Should().Be((0, 0));
    }

    private static (int Open, int Stray) Balance(IReadOnlyList<ContentOperator> operators)
    {
        var (open, stray) = (0, 0);
        foreach (var op in operators)
        {
            if (op.Name == "q") open++;
            else if (op.Name == "Q" && open > 0) open--;
            else if (op.Name == "Q") stray++;
        }
        return (open, stray);
    }
}
