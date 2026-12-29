using System.Globalization;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// A text selection redacted with the fixed marker: the saved page must be the same whatever the text was. The words
/// are looked for with <see cref="SavedPdfLeakScanner"/>, which doesn't use Excise's reader.
/// </summary>
public class SelectedTextMarkerTests
{
    private static readonly RedactionOptions Fixed = RedactionOptions.Default with { Width = WidthPolicy.FixedMarker };

    [Theory]
    [InlineData("BT /F1 12 Tf 72 700 Td (Paid to {0} in May) Tj ET")]
    [InlineData("BT /F1 12 Tf 72 700 Td (Paid to ) Tj ({0}) Tj ( in May) Tj ET")]
    [InlineData("BT /F1 1 Tf 0 12 -12 0 300 100 Tm (Paid to {0} in May) Tj ET")]       // up the page
    [InlineData("BT /F1 12 Tf 72 700 Td (Paid to {0}) Tj ET")]
    public void TheSavedPageIsTheSameForEveryName(string content)
    {
        var pages = new[] { "Lee", "Fjord", "Quigley" }.Select(name =>
        {
            var (document, saved) = Redact(content.Replace("{0}", name), [name], []);
            using (document)
            {
                SavedPdfLeakScanner.FindTerm(saved, name).Should().BeEmpty();
                return Content(document);
            }
        }).ToList();

        pages[0].Should().Contain(" re");
        pages[1].Should().Be(pages[0]);
        pages[2].Should().Be(pages[0]);
    }

    [Fact]
    public void ASelectionOverTwoLines_GetsAMarkerOnEach()
    {
        const string content = "BT /F1 12 Tf 14 TL 72 700 Td (Paid to {0}) Tj T* ({1} in May) Tj ET";
        var pages = new[] { ("Anne", "Lee"), ("Wilhelmina", "Quigley") }.Select(name =>
        {
            var (document, _) = Redact(content.Replace("{0}", name.Item1).Replace("{1}", name.Item2), [name.Item1, name.Item2], [], oneArea: true);
            using (document) return Boxes(document);
        }).ToList();

        pages[0].Should().HaveCount(2);
        pages[0].Should().OnlyContain(box => Math.Abs(box.Width - 24) < 0.5, "a marker is two ems wide");
        pages[1].Should().Equal(pages[0]);
    }

    [Fact]
    public void ADraggedAreaOnTheSamePage_KeepsItsOwnBox()
    {
        var area = new PdfRectangle(60, 595, 200, 615);

        var (document, _) = Redact("BT /F1 12 Tf 72 700 Td (Paid to Quigley in May) Tj 0 -100 Td (Account 1234) Tj ET", ["Quigley"], [area]);

        using (document) Boxes(document).Should().Contain(area).And.HaveCount(2);
    }

    [Fact]
    public void WithoutTheFixedMarker_TheSelectionIsTheBox()
    {
        var (document, _) = Redact("BT /F1 12 Tf 72 700 Td (Paid to Quigley in May) Tj ET", ["Quigley"], [], options: RedactionOptions.Default);

        using (document) Boxes(document).Should().ContainSingle().Which.Width.Should().BeApproximately(7 * 7.2, 0.1);
    }

    private static (PdfDocument Document, byte[] Saved) Redact(string content, string[] selected, PdfRectangle[] areas,
        bool oneArea = false, RedactionOptions? options = null)
    {
        var document = PdfDocument.Open(MarksOnOneLineTests.PdfOf(content));
        var page = document.GetPage(1);
        var text = string.Concat(page.Letters.Select(l => l.Value));
        var boxes = selected.Select(word => RedactionBoxes.BoundingBoxOf(
            page.Letters.Skip(text.IndexOf(word, StringComparison.Ordinal)).Take(word.Length).ToList())).ToList();
        if (oneArea)
            boxes = [new PdfRectangle(boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top))];
        AreaRedactionBatch.Apply(document,
            [.. boxes.Select(b => new AreaRedactionMark(page, b, true)), .. areas.Select(a => new AreaRedactionMark(page, a, false))],
            options ?? Fixed);
        return (document, document.SaveToBytes());
    }

    private static string Content(PdfDocument document) => RawPdf.Text(document.GetPage(1).GetContentStreamBytes());

    private static List<PdfRectangle> Boxes(PdfDocument document) =>
        Regex.Matches(Content(document), @"([-\d.]+) ([-\d.]+) ([-\d.]+) ([-\d.]+) re").Select(m =>
        {
            double N(int i) => double.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture);
            return new PdfRectangle(N(1), N(2), N(1) + N(3), N(2) + N(4));
        }).ToList();
}
