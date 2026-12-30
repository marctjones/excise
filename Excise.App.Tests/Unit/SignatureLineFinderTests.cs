using System.Linq;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>Where a signature lands on a form without fields (#2693).</summary>
public class SignatureLineFinderTests
{
    private static double[] Lines(bool initials, params (string Text, double X, double Y)[] texts)
    {
        using var document = PdfDocument.CreateNew();
        var page = document.Pages.AddBlank();
        using (var g = page.GetGraphics())
        {
            foreach (var (text, x, y) in texts)
            {
                if (text == "-")
                    g.DrawLine(x, y, x + 200, y, new PdfPen(PdfColor.Black, 1));
                else
                    g.DrawString(text, PdfFont.Helvetica(10), PdfBrush.Black, x, y);
            }
        }
        using var read = PdfDocument.Open(document.SaveToBytes());
        return SignatureLineFinder.Find(read.GetPage(1), initials).Select(l => l.Bottom).ToArray();
    }

    [Fact]
    public void ALineAboveOrBesideTheWord_IsFound_FromTheTopDown()
    {
        Lines(false, ("-", 72, 300), ("Signature", 72, 288), ("-", 300, 300), ("Date", 300, 288),
                ("Client signature:", 72, 500), ("-", 170, 500))
            .Should().HaveCount(2).And.BeInDescendingOrder().And.OnlyContain(y => y > 299 && y < 502);
    }

    [Theory]
    [InlineData("Signature: ____________________")]
    [InlineData("Signature:____________________")]
    [InlineData("Please sign here ____________________ today")]
    public void ARowOfUnderscores_IsALine(string text) => Lines(false, (text, 72, 300)).Should().HaveCount(1);

    [Fact]
    public void InitialsHaveTheirOwnLines()
    {
        var form = new[] { ("Initials ____________", 72.0, 300.0), ("Signature ____________", 72.0, 200.0) };
        Lines(true, form).Should().ContainSingle().Which.Should().BeGreaterThan(280);
        Lines(false, form).Should().ContainSingle().Which.Should().BeLessThan(220);
    }

    [Fact]
    public void ARuleUnderAHeading_IsNotALineToSignOn() =>
        Lines(false, ("-", 72, 700), ("Read this and sign and date it below.", 72, 688), ("Total ____________", 72, 600))
            .Should().BeEmpty();
}
