using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// Several marks on one line, under the width settings that move the rest of the line. What is left is read from
/// the strings in the saved content stream, not with Excise's own text extraction.
/// </summary>
public class MarksOnOneLineTests
{
    private static readonly string[] Paragraph =
    [
        "This is the opening line of the notice here",
        "Agreement between parties",
        "Paid by JOHNSMITH to MARYJONES today",
        "and signed on the third of May",
        "Witnessed at the county office building",
    ];

    public static TheoryData<string, WidthPolicy, bool> Cases()
    {
        var data = new TheoryData<string, WidthPolicy, bool>();
        foreach (var layout in new[] { "left", "centre", "right", "sideways" })
            foreach (var width in new[] { WidthPolicy.CloseGap, WidthPolicy.QuantizeGap, WidthPolicy.FixedMarker })
                foreach (var textSelection in new[] { false, true })
                    data.Add(layout, width, textSelection);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void EveryMarkedLetterGoes_AndNoOther(string layout, WidthPolicy width, bool textSelection)
    {
        using var document = PdfDocument.Open(PdfOf(Content(layout)));
        var page = document.GetPage(1);
        var options = RedactionOptions.Default with { Width = width };
        AreaRedactionMark[] marks =
        [
            new(page, BoxOf(page, "JOHNSMITH"), textSelection),
            new(page, BoxOf(page, "MARYJONES"), textSelection),
        ];

        AreaRedactionBatch.Apply(document, marks, options);

        StringsIn(document).Should().Be(
            string.Concat(Paragraph).Replace("JOHNSMITH", "").Replace("MARYJONES", "").Replace(" ", ""));
        var report = RedactedCopySafetyPolicy.Evaluate(document, RedactedCopySafetyRequest.ForAreas(
            [
                new RedactedCopySafetyArea(1, PdfPageRect.FromContentPoints(1, marks[0].Area), "JOHNSMITH"),
                new RedactedCopySafetyArea(1, PdfPageRect.FromContentPoints(1, marks[1].Area), "MARYJONES"),
            ], options));
        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Verified);
        report.Warnings.Should().NotContain(w => w.StartsWith("Marked text was not fully removed"));
    }

    [Fact]
    public void LettersLeftBehind_AreNotReportedAsVerified()
    {
        using var document = PdfDocument.Open(PdfOf(Content("left")));
        document.RedactionLedger.RecordMarkedLettersLeft(1, 3);

        var report = RedactedCopySafetyPolicy.Evaluate(document, RedactedCopySafetyRequest.ForAreas(
            [new RedactedCopySafetyArea(1, PdfPageRect.FromContentPoints(1, new PdfRectangle(0, 0, 9, 9)), "NOTHERE")],
            RedactionOptions.Default));

        report.ContentVerificationStatus.Should().Be(RedactedContentVerificationStatus.Warning);
        report.Warnings.Should().Contain(w => w.Contains("3 marked characters are still on page 1"));
    }

    /// <summary>With the fixed marker, each box is where its line left the room for it.</summary>
    [Fact]
    public void FixedMarker_TheBoxesCoverNoOtherText()
    {
        using var document = PdfDocument.Open(PdfOf(Content("left")));
        var page = document.GetPage(1);
        // The first mark reaches well past its word, so the text after it moves.
        var first = BoxOf(page, "JOHNSMITH");
        AreaRedactionBatch.Apply(document,
            [
                new(page, new PdfRectangle(first.Left, first.Bottom, first.Right + 6, first.Top), false),
                new(page, BoxOf(page, "MARYJONES"), false),
            ],
            RedactionOptions.Default with { Width = WidthPolicy.FixedMarker });

        var boxes = Regex.Matches(ContentOf(document), @"0 0 0 rg\s+(\S+) (\S+) (\S+) (\S+) re")
            .Select(m => m.Groups.Values.Skip(1).Select(g => double.Parse(g.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray())
            .Select(r => new PdfRectangle(r[0], r[1], r[0] + r[2], r[1] + r[3])).ToList();
        boxes.Should().HaveCount(2);
        document.GetPage(1).Letters
            .Where(l => !string.IsNullOrWhiteSpace(l.Value))
            .Where(l => boxes.Exists(b => GlyphRemovalStrategy.CenterPoint.Selects(l.GlyphRectangle, b)))
            .Select(l => l.Value).Should().BeEmpty();
    }

    // Courier 12: every character is 7.2 wide.
    private static string Content(string layout)
    {
        var sb = new StringBuilder("BT /F1 12 Tf\n");
        var y = 700;
        foreach (var line in Paragraph)
        {
            var width = line.Length * 7.2;
            var x = layout switch { "centre" => 306 - width / 2, "right" => 540 - width, _ => 72 };
            sb.Append(layout == "sideways"
                ? FormattableString.Invariant($"0 1 -1 0 {y - 300} 72 Tm ({line}) Tj\n")
                : FormattableString.Invariant($"1 0 0 1 {x:F2} {y} Tm ({line}) Tj\n"));
            y -= 16;
        }
        return sb.Append("ET").ToString();
    }

    private static PdfRectangle BoxOf(PdfPage page, string word)
    {
        var letters = page.Letters.ToList();
        var at = string.Concat(letters.Select(l => l.Value)).IndexOf(word, StringComparison.Ordinal);
        var boxes = letters.Skip(at).Take(word.Length).Select(l => l.GlyphRectangle.Normalize()).ToList();
        return new PdfRectangle(boxes.Min(b => b.Left) + 0.5, boxes.Min(b => b.Bottom) + 0.5,
            boxes.Max(b => b.Right) - 0.5, boxes.Max(b => b.Top) - 0.5);
    }

    private static string ContentOf(PdfDocument document)
    {
        using var saved = PdfDocument.Open(document.SaveToBytes());
        return Encoding.Latin1.GetString(saved.GetPage(1).GetContentStreamBytes());
    }

    internal static string StringsIn(PdfDocument document) =>
        string.Concat(Regex.Matches(ContentOf(document), @"\(([^)]*)\)").Select(m => m.Groups[1].Value)).Replace(" ", "");

    internal static byte[] PdfOf(string content)
    {
        string[] objects =
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            "<</Type/Page/Parent 2 0 R/MediaBox[0 0 612 792]/Resources<</Font<</F1 5 0 R>>>>/Contents 4 0 R>>",
            $"<</Length {content.Length}>>\nstream\n{content}\nendstream",
            "<</Type/Font/Subtype/Type1/BaseFont/Courier>>",
        ];
        return PdfOf(objects);
    }

    internal static byte[] PdfOf(string[] objects)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        foreach (var body in objects)
        {
            offsets.Add(sb.Length);
            sb.Append($"{offsets.Count} 0 obj\n{body}\nendobj\n");
        }
        var xref = sb.Length;
        sb.Append($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) sb.Append($"{offset:D10} 00000 n \n");
        sb.Append($"trailer\n<</Size {offsets.Count + 1}/Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
