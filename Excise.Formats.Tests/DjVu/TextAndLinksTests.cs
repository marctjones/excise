using AwesomeAssertions;
using Xunit;
using Excise.Formats.DjVu;
using Excise.Formats.DjVu.Mask;

namespace Excise.Formats.Tests.DjVu;

public class TextAndLinksTests
{
    [Fact]
    public void Words_are_over_their_letters()
    {
        var page = Sample.Open("book.djvu").Pages[1];
        var words = Words(page.ReadText()!.Page!).ToList();
        var mask = page.DecodeMask()!.Draw();

        words.Select(word => word.Text.Trim()).Should().Equal("Вторая", "страница", "этой", "книги.");
        foreach (var word in words)
        {
            Black(word.Left, word.Bottom, word.Width, word.Height).Should().BeGreaterThan(100);
            Black(word.Left - 5, word.Bottom, 4, word.Height).Should().Be(0);
        }

        int Black(int left, int bottom, int width, int height) =>
            (from x in Enumerable.Range(left, width)
             from y in Enumerable.Range(mask.Height - bottom - height, height)
             where mask[x, y]
             select x).Count();
    }

    [Fact]
    public void Bookmarks_keep_their_nesting_and_lead_to_pages()
    {
        var document = Sample.Open("book.djvu");

        document.Bookmarks.Select(b => b.Title).Should().Equal("First page", "Вторая", "Site");
        document.Bookmarks[0].Children.Should().ContainSingle().Which.Title.Should().Be("Third page");
        document.FindPage(document.Bookmarks[0].Children[0].Url).Should().Be(2);
        document.FindPage(document.Bookmarks[2].Url).Should().BeNull();
        document.FindPage("#p1.djvu").Should().Be(1);
        document.FindPage("#-1", from: 2).Should().Be(1);
        document.FindPage("#+1", from: 2).Should().BeNull();
        document.FindPage("#99").Should().BeNull();
    }

    [Fact]
    public void Links_give_their_address_and_area() =>
        Sample.Open("book.djvu").Pages[2].ReadLinks().Should().Equal(
            new DjVuLink("#1", "To the first page", 40, 280, 100, 40),
            new DjVuLink("https://example.com/a?b=(1)", "A \"site\"", 200, 200, 100, 60));

    [Fact]
    public void Page_labels_size_and_rotation_are_read()
    {
        var pages = Sample.Open("book.djvu").Pages;

        pages[1].Title.Should().Be("ii");
        pages[0].Info.Should().Be(new DjVuPageInfo(600, 400, 150, 0));
        pages[2].Info.Rotation.Should().NotBe(0);
    }

    private static IEnumerable<DjVuTextZone> Words(DjVuTextZone zone) =>
        zone.Kind == DjVuZoneKind.Word ? [zone] : zone.Children.SelectMany(Words);
}
