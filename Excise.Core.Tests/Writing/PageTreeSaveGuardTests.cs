using System;
using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Parsing;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Writing;

/// <summary>
/// #2141: a page tree whose root, or a leaf, is the cross-reference stream.
/// The writer drops /XRef and /ObjStm streams as bookkeeping, so before the
/// fix a plain open-and-save wrote the Catalog alone and returned success.
/// The save must refuse instead of writing a file with no pages.
/// </summary>
public class PageTreeSaveGuardTests
{
    internal static byte[] Fixture()
    {
        var path = TestRepoLayout.FindFile("test-pdfs", "generated-regressions", "hybrid-xrefstm-revision-probe.pdf");
        path.Should().NotBeNull("the fixture is checked in");
        return File.ReadAllBytes(path!);
    }

    /// <summary>Replace <paramref name="from"/> with a string of the same length, exactly once.</summary>
    internal static byte[] Mutate(byte[] pdf, params (string From, string To)[] edits)
    {
        var text = Encoding.Latin1.GetString(pdf);
        foreach (var (from, to) in edits)
        {
            var at = text.IndexOf(from, StringComparison.Ordinal);
            at.Should().BeGreaterThanOrEqualTo(0, $"the fixture contains \"{from}\"");
            text.IndexOf(from, at + 1, StringComparison.Ordinal).Should().Be(-1, $"\"{from}\" occurs once");
            text = text[..at] + to + text[(at + from.Length)..];
        }
        return Encoding.Latin1.GetBytes(text);
    }

    /// <summary>The three mutations the fuzz row found (seed 9621, iteration 1378).</summary>
    internal static byte[] IssueRepro() => Mutate(Fixture(),
        ("/Type /Catalog /Pages 2 0 R", "/Type /Catalog /Pages 6 0 R"),
        ("/MediaBox [0 0 200 300]", "/MediaBox 0 0 200 300]"),
        ("/Parent 2 0 R", "/Parent 21 0 R"));

    [Fact]
    public void PagesRootIsTheXRefStream_PlainSave_RefusesInsteadOfWritingTheCatalogAlone()
    {
        using var doc = PdfDocument.Open(IssueRepro());

        var save = () => doc.SaveToBytes();

        save.Should().Throw<PdfParseException>().WithMessage("*page tree*");
    }

    [Fact]
    public void PagesRootIsTheXRefStream_SaveOverTheSource_LeavesTheFileUntouched()
    {
        var repro = IssueRepro();
        var dir = Path.Combine(Path.GetTempPath(), $"excise-2141-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "damaged.pdf");
            File.WriteAllBytes(path, repro);
            using (var doc = PdfDocument.Open(path))
            {
                var save = () => doc.Save(path);
                save.Should().Throw<PdfParseException>();
            }

            File.ReadAllBytes(path).Should().Equal(repro);
            Directory.GetFiles(dir).Should().ContainSingle("the temporary file is removed");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void PagesRootIsTheXRefStream_SaveAfterViewingThePage_Refuses()
    {
        using var doc = PdfDocument.Open(Mutate(Fixture(),
            ("/Type /Catalog /Pages 2 0 R", "/Type /Catalog /Pages 6 0 R")));
        doc.PageCount.Should().Be(1, "excise shows the xref stream as a page today");
        _ = doc.GetPage(1);

        var save = () => doc.SaveToBytes();

        save.Should().Throw<PdfParseException>().WithMessage("*page tree*");
    }

    [Fact]
    public void LeafIsTheXRefStream_SaveAfterViewingThePage_Refuses()
    {
        // The Pages node is object 2 inside the ObjStm; its only kid becomes the xref stream.
        using var doc = PdfDocument.Open(Mutate(Fixture(),
            ("/MediaBox [0 0 200 350] /Count 1 /Kids [3 0 R]", "/MediaBox [0 0 200 350] /Count 1 /Kids [6 0 R]")));
        doc.Pages.Count.Should().Be(1);
        _ = doc.Pages[0];

        var save = () => doc.SaveToBytes();

        save.Should().Throw<PdfParseException>().WithMessage("*page*");
    }

    [Fact]
    public void IntactFixture_SavesAndReopensWithItsPageAndContent()
    {
        using var doc = PdfDocument.Open(Fixture());
        _ = doc.GetPage(1);

        var saved = doc.SaveToBytes();

        using var reopened = PdfDocument.Open(saved);
        reopened.PageCount.Should().Be(1);
        reopened.GetPage(1).Height.Should().Be(350);
        Encoding.Latin1.GetString(reopened.GetPage(1).GetContentStreamBytes())
            .Should().Contain("50 50 re f");
    }
}
