using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>A page's text follows an edit of its form fields and comments, also when it was read before.</summary>
public class PageTextAfterEditTests
{
    private static PdfDocument OneFieldForm()
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.AddTextField(1, new PdfRectangle(72, 700, 300, 720), "Name", defaultValue: "Alice");
        using var stream = new MemoryStream();
        document.Save(stream);
        return PdfDocument.Open(stream.ToArray());
    }

    private static string LettersOf(PdfPage page) => string.Concat(page.Letters.Select(l => l.Value));

    [Fact]
    public void AFieldsNewValue_IsTheOnlyOneRead()
    {
        using var document = OneFieldForm();
        var page = document.GetPage(1);
        page.Text.Should().Contain("Alice");
        LettersOf(page).Should().Contain("Alice");

        document.GetAcroForm()!.FindField("Name")!.SetValue("Zebra");

        page.Text.Should().Contain("Zebra").And.NotContain("Alice");
        LettersOf(page).Should().Contain("Zebra").And.NotContain("Alice");
    }

    [Fact]
    public void AFieldOnAnotherPageNow_IsStillFound()
    {
        using var document = OneFieldForm();
        var field = document.GetAcroForm()!.FindField("Name")!;
        document.Pages.AddBlank();
        document.Pages.Move(0, 1);
        LettersOf(document.GetPage(2)).Should().Contain("Alice");

        field.SetValue("Zebra");

        LettersOf(document.GetPage(2)).Should().Contain("Zebra").And.NotContain("Alice");
    }

    [Fact]
    public void AnAddedField_AndItsRemoval_ChangeThePagesText()
    {
        using var document = OneFieldForm();
        var page = document.GetPage(1);
        _ = page.Letters;

        document.AddTextField(1, new PdfRectangle(72, 600, 300, 620), "Second", defaultValue: "Zebra");
        LettersOf(page).Should().Contain("Zebra");

        document.RemoveField("Second");
        LettersOf(page).Should().NotContain("Zebra").And.Contain("Alice");
    }

    [Fact]
    public void AnAddedTextBox_ItsRemoval_AndTheUndoOfThat_ChangeThePagesText()
    {
        using var document = OneFieldForm();
        var page = document.GetPage(1);
        _ = page.Letters;

        var box = document.AddFreeTextAnnotation(1, new PdfRectangle(72, 500, 300, 560), "Zebra");
        LettersOf(page).Should().Contain("Zebra");

        var before = PageAnnotationsSnapshot.Capture(document, 1, box)!;
        document.RemoveAnnotation(1, box);
        LettersOf(page).Should().NotContain("Zebra");

        before.Restore(document);
        LettersOf(page).Should().Contain("Zebra");
    }

    [Fact]
    public void AValueTypedAfterThePageWasRead_IsRedacted()
    {
        using var document = OneFieldForm();
        _ = document.GetPage(1).Letters;
        document.GetAcroForm()!.FindField("Name")!.SetValue("Zebra");

        document.RedactText("Zebra", RedactionOptions.Default);

        using var stream = new MemoryStream();
        document.Save(stream);
        SavedPdfLeakScanner.FindTerm(stream.ToArray(), "Zebra").Should().BeEmpty();
        using var saved = PdfDocument.Open(stream.ToArray());
        LettersOf(saved.GetPage(1)).Should().NotContain("Zebra");
        saved.GetAcroForm()?.FindField("Name")?.Value.Should().NotBe("Zebra");
    }
}
