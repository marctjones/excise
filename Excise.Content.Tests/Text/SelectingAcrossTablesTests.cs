using AwesomeAssertions;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

/// <summary>
/// Drags into, inside and over tables (#2750, #2770). The pages are laid out letter by letter here,
/// so the right answer is known without asking another reader.
/// </summary>
public sealed class SelectingAcrossTablesTests
{
    private const double GlyphWidth = 5, GlyphHeight = 9, Leading = 14;

    private readonly List<Letter> _page = [];
    private double _y = 700;

    /// <summary>One line of the page: words and where they start.</summary>
    private void Line(params (double X, string Text)[] cells)
    {
        foreach (var (left, text) in cells)
        {
            var x = left;
            foreach (var c in text)
            {
                if (c != ' ')
                    _page.Add(new Letter(c.ToString(), new PdfRectangle(x, _y, x + GlyphWidth, _y + GlyphHeight),
                        GlyphHeight, "F", x, _y, GlyphWidth, c));
                x += GlyphWidth;
            }
        }
        _y -= Leading;
    }

    /// <summary>A drag from the first letter of one text to the last letter of another, and its copied lines.</summary>
    private string[] Drag(string from, string to)
    {
        var painted = string.Concat(_page.Select(l => l.Value));
        var first = painted.IndexOf(from.Replace(" ", ""), StringComparison.Ordinal);
        to = to.Replace(" ", "");
        var last = painted.IndexOf(to, StringComparison.Ordinal) + to.Length - 1;
        var reading = TextSelectionEngine.SortReadingOrder(_page);
        return TextSelectionEngine.BuildSelection(
                reading, _page, _page[first], _page[last], TextSelectionEngine.EstimateColumnGap(reading))
            .Text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private void RentTable()
    {
        Line((72, "Rent for the two years"));
        Line((72, "Item"), (200, "Net"), (300, "Gross"));
        Line((72, "Rent, in all"), (200, "1,200"), (300, "1,450"));
        Line((72, "probability"));
        Line((72, "Parking"), (200, "80"), (300, "95"));
        Line((72, "Cleaning"), (200, "37"), (300, "62"));
        Line((72, "After the table."));
    }

    [Fact] // #2750: no line of the page runs across the spaces between the columns
    public void OverATable_TakesAllItsColumns()
    {
        RentTable();

        Drag("Rent for", "table.").Should().Equal(
            "Rent for the two years", "Item Net Gross", "Rent, in all 1,200 1,450", "probability",
            "Parking 80 95", "Cleaning 37 62", "After the table.");
    }

    [Fact]
    public void FromAboveIntoATable_TakesWholeRowsUpToTheCell()
    {
        RentTable();

        Drag("Rent for", "Parking").Should().Equal(
            "Rent for the two years", "Item Net Gross", "Rent, in all 1,200 1,450", "probability", "Parking");
    }

    [Fact] // #2770
    public void CellsAndRows_LeaveTheOtherRowsOut()
    {
        RentTable();

        Drag("80", "95").Should().Equal("80 95");
        Drag("Parking", "62").Should().Equal("Parking 80 95", "Cleaning 37 62");
    }

    [Fact]
    public void DownOneColumnOfATable_StaysInTheColumn()
    {
        RentTable();

        Drag("1,200", "37").Should().Equal("1,200", "80", "37");
    }

    [Fact] // the last cell goes on in a second line, and nothing but words stands in the table
    public void TableOfWords_IsReadByRow_WithTheRestOfItsLastCell()
    {
        Line((72, "Who to ask"));
        Line((72, "Name"), (200, "Part"), (300, "Room"));
        Line((72, "Ada Fielding"), (200, "Books"), (300, "upstairs"));
        Line((72, "Ben Okafor"), (200, "Building"), (300, "cellar"));
        Line((300, "or yard"));
        Line((72, "Ask soon."));

        Drag("Who", "soon.").Should().Equal("Who to ask", "Name Part Room", "Ada Fielding Books upstairs",
            "Ben Okafor Building cellar", "or yard", "Ask soon.");
    }

    [Fact] // two signature blocks have cells on shared lines too
    public void SignatureBlocksSideBySide_StayTwoColumns()
    {
        Line((72, "Landlord"), (300, "Tenant"));
        Line((72, "Name: Ada Fielding"), (300, "Name: Ben Okafor"));
        Line((72, "Title: Director"), (300, "Title: Manager"));
        Line((72, "Date: 9 May 2026"), (300, "Date: 12 May 2026"));

        Drag("Landlord", "9 May 2026").Should().Equal(
            "Landlord", "Name: Ada Fielding", "Title: Director", "Date: 9 May 2026");
    }

    [Fact] // the numbers of a list stand apart from its text, as figures do in a table
    public void NumberedListsSideBySide_StayTwoColumns()
    {
        string[] left = ["the rent", "the deposit", "the garden", "the roof"], right = ["the keys", "the bins", "the stairs", "the cellar"];
        for (var i = 0; i < left.Length; i++)
            Line((72, $"{i + 1}."), (100, left[i]), (300, $"{i + 5}."), (328, right[i]));

        string.Join(' ', Drag("1.", "the roof")).Should().ContainAll(left).And.NotContainAny(right);
    }

    [Fact] // the text of a drawn mark names the terms redaction looks for, so it must not change with selection
    public void ADrawnMarkOverATable_ListsItsTextColumnByColumn()
    {
        Line((72, "Parking"), (300, "80"));
        Line((72, "Cleaning"), (300, "45"));
        Line((72, "Heating"), (300, "60"));
        Line((72, "Repairs"), (300, "75"));

        TextSelectionEngine.JoinText(TextSelectionEngine.SelectInRectangle(
                _page, new PdfRectangle(0, 0, 600, 800), GlyphRemovalStrategy.AnyOverlap))
            .Should().Be("Parking\nCleaning\nHeating\nRepairs\n80\n45\n60\n75");
    }
}
