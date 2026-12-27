using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Redaction;

/// <summary>
/// A double-clicked word, marked and redacted, on a page with tight lines in two sizes. The area comes from the
/// reading order, as in the viewer. What is left is read from the strings in the saved content stream.
/// </summary>
public class SelectedWordRedactionTests
{
    private static readonly (double X, double Y, double Size, string Text)[] TightLines =
    [
        (72, 700, 12, "Railroad rates have gone up"),
        (75, 692, 9, "Shippers pay more than in the year before"),
        (72, 682, 12, "Shares of the market"),
        (75, 674, 9, "Most of them had no other choice"),
    ];

    public static TheoryData<int, int> Words()
    {
        var data = new TheoryData<int, int>();
        for (var line = 0; line < TightLines.Length; line++)
            for (var word = 0; word < TightLines[line].Text.Split(' ').Length; word++)
                data.Add(line, word);
        return data;
    }

    [Theory]
    [MemberData(nameof(Words))]
    public void EveryLetterOfASelectedWordGoes(int line, int word)
    {
        // The word is spelled in digits, so that any letter left of it shows.
        var words = TightLines[line].Text.Split(' ');
        words[word] = "1234567890"[..words[word].Length];
        var lines = TightLines.Select((l, i) => i == line ? l with { Text = string.Join(' ', words) } : l);
        using var document = PdfDocument.Open(MarksOnOneLineTests.PdfOf(
            "BT " + string.Concat(lines.Select(l => $"/F1 {l.Size} Tf 1 0 0 1 {l.X} {l.Y} Tm ({l.Text}) Tj ")) + "ET"));
        var page = document.GetPage(1);
        var pressed = page.Letters.Where(l => char.IsAsciiDigit(l.Value[0])).ElementAt(words[word].Length / 2);

        AreaRedactionBatch.Apply(document, [new(page, SelectedArea(page, pressed), true)], RedactionOptions.Default);

        string.Concat(MarksOnOneLineTests.StringsIn(document).Where(char.IsAsciiDigit)).Should().Be("");
    }

    /// <summary>The box around the word at a letter, as the viewer reports a double-click.</summary>
    private static PdfRectangle SelectedArea(PdfPage page, Letter pressed)
    {
        var reading = TextSelectionEngine.SortReadingOrder(page.Letters);
        var (first, last) = TextSelectionEngine.WordAt(reading, pressed)!.Value;
        var boxes = TextSelectionEngine
            .ColumnAwareRange(reading, first, last, TextSelectionEngine.EstimateColumnGap(reading))
            .Select(letter => letter.GlyphRectangle).ToList();
        return new PdfRectangle(boxes.Min(b => b.Left), boxes.Min(b => b.Bottom), boxes.Max(b => b.Right), boxes.Max(b => b.Top));
    }
}
