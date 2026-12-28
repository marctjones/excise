using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// One mark over straight and quarter-turned text, as beside a turned margin
/// note. Each direction keeps its own gap: a turned run is on no line, so
/// looking for the leftmost run's line threw when that run was a turned one.
/// </summary>
public class MixedDirectionMarkTests
{
    private const string Straight = "1 0 0 1 100 700 Tm (Secret) Tj ( after) Tj";
    private const string Turned = "0 1 -1 0 95 690 Tm (Hidden) Tj ( beyond) Tj";
    private static readonly PdfRectangle Mark = new(80, 685, 138, 727);

    [Theory]
    [InlineData(WidthPolicy.OvershootPreserveLayout, true)]
    [InlineData(WidthPolicy.OvershootPreserveLayout, false)]
    [InlineData(WidthPolicy.CloseGap, true)]
    [InlineData(WidthPolicy.CloseGap, false)]
    [InlineData(WidthPolicy.CollapsePreserveLayout, true)]
    [InlineData(WidthPolicy.CollapsePreserveLayout, false)]
    [InlineData(WidthPolicy.FixedMarker, true)]
    [InlineData(WidthPolicy.FixedMarker, false)]
    [InlineData(WidthPolicy.QuantizeGap, true)]
    [InlineData(WidthPolicy.QuantizeGap, false)]
    public void BothDirectionsAreRemoved_AndTheTextAfterThemIsKept(WidthPolicy width, bool straightFirst)
    {
        using var redacted = Redact(width, straightFirst);

        var saved = Encoding.Latin1.GetString(redacted.GetPage(1).GetContentStreamBytes());
        saved.Should().NotContain("Secret").And.NotContain("Hidden");
        var kept = string.Concat(redacted.GetPage(1).Letters.Select(l => l.Value));
        kept.Should().Contain("after").And.Contain("beyond");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheMarker_CoversNoKeptText_InEitherDirection(bool straightFirst)
    {
        using var redacted = Redact(WidthPolicy.FixedMarker, straightFirst);

        var letters = redacted.GetPage(1).Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        letters.Where(l => Math.Abs(l.BaselineAngle) < 0.1).Min(l => l.StartX).Should().BeGreaterThanOrEqualTo(Mark.Right - 0.01);
        letters.Where(l => Math.Abs(l.BaselineAngle) > 0.1).Min(l => l.StartY).Should().BeGreaterThanOrEqualTo(Mark.Top - 0.01);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheRoundedGap_IsKeptInBothDirections(bool straightFirst)
    {
        using var redacted = Redact(WidthPolicy.QuantizeGap, straightFirst);

        // Closed fully, the kept text would start where the removed text did.
        var letters = redacted.GetPage(1).Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();
        letters.Where(l => Math.Abs(l.BaselineAngle) < 0.1).Min(l => l.StartX).Should().BeGreaterThan(110);
        letters.Where(l => Math.Abs(l.BaselineAngle) > 0.1).Min(l => l.StartY).Should().BeGreaterThan(700);
    }

    private static PdfDocument Redact(WidthPolicy width, bool straightFirst)
    {
        var document = PdfDocument.Open(Pdf(straightFirst ? $"{Straight} {Turned}" : $"{Turned} {Straight}"));
        document.GetPage(1).RedactAreasWithReport([Mark], new RedactionOptions { Width = width });
        return document;
    }

    private static byte[] Pdf(string text)
    {
        var content = $"BT /F1 12 Tf {text} ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];
        var pdf = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
