using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>Which pages show a picture, so may hold text excise cannot read (#2568).</summary>
public class ImageTextCoverageTests
{
    [Fact]
    public void PagesThatMayHoldImageText_ListsOnlyThePagesWithAnImage()
    {
        using var source = PdfDocument.CreateNew();
        for (var i = 1; i <= 3; i++)
        {
            var page = source.Pages.AddBlank();
            using var graphics = page.GetGraphics();
            graphics.DrawString($"Page {i}", PdfFont.Helvetica(12), PdfBrush.Black, 72, 700);
            if (i == 2)
                graphics.DrawImage(PdfImage.FromRgb(2, 2, new byte[2 * 2 * 3]), 72, 500, 50, 50);
        }
        using var document = PdfDocument.Open(source.SaveToBytes());

        ImageTextCoverage.PagesThatMayHoldImageText(document, TestContext.Current.CancellationToken).Should().Equal(2);
    }
}
