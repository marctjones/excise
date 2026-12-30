using AwesomeAssertions;
using Excise.Authoring.Editing;
using Excise.Content;
using Excise.Core.Document;
using Excise.Drawing;
using Excise.Fonts;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Authoring.Tests.Editing;

public class PdfTypewriterTextOperationTests
{
    // #1978: preflight every box before drawing anything; saving is not permission to drop text.
    [Theory]
    [InlineData("EXCISE QA typewriter 3.16.0 r t R T", 140, 15)]
    [InlineData("FIRSTLINE\nLASTLINE", 220, 15)]
    [InlineData("ONE", 220, 1)]
    public void Apply_OverflowIsRefusedBeforeAnyEditIsDrawn(string text, double width, double height)
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        document.Pages.AddBlank(300, 400);
        var fine = PdfTypewriterTextOperation.Create(1, new PdfRectangle(40, 250, 260, 290), "KEEPME");
        var overflow = PdfTypewriterTextOperation.Create(2, new PdfRectangle(40, 100, 40 + width, 100 + height), text);
        var before = document.GetPages().Select(page => page.Dictionary.ToString()).ToArray();

        var apply = () => PdfTypewriterTextApplier.Apply(document, new[] { fine, overflow });

        apply.Should().Throw<ArgumentException>().WithMessage("*page 2*resize*");
        document.GetPages().Select(page => page.Dictionary.ToString()).Should().Equal(before,
            "refusal must leave every page dictionary and its resources untouched (save IDs are not stable)");
        document.GetPages().Select(page => page.Text).Should().OnlyContain(text => text.Length == 0);
        fine.IsPending.Should().BeTrue();
        overflow.IsPending.Should().BeTrue();
    }

    [Fact]
    public void Apply_ResizedBoxPreservesTheCompleteMarker()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(400, 500);
        const string marker = "EXCISE QA typewriter 3.16.0 r t R T";
        var operation = PdfTypewriterTextOperation.Create(1, new PdfRectangle(40, 250, 360, 290), marker);

        PdfTypewriterTextApplier.Apply(document, operation).IsPending.Should().BeFalse();
        using var reopened = PdfDocument.Open(document.SaveToBytes());
        reopened.GetPage(1).Text.Should().Contain(marker);
    }

    [Fact]
    public void Create_StoresTextBoundsStyleAndPendingState()
    {
        var bounds = new PdfRectangle(72, 650, 240, 690);
        var style = new PdfTypewriterTextStyle(
            PdfFont.StandardFonts.Courier,
            fontSize: 10,
            color: PdfColor.Blue,
            alignment: TextAlignment.Center);

        var operation = PdfTypewriterTextOperation.Create(1, bounds, "Typed value", style);

        operation.Id.Should().NotBe(Guid.Empty);
        operation.PageNumber.Should().Be(1);
        operation.Bounds.Should().Be(bounds);
        operation.Text.Should().Be("Typed value");
        operation.Style.Should().Be(style);
        operation.Status.Should().Be(PdfEditOperationStatus.Pending);
        operation.IsPending.Should().BeTrue();
        operation.HasText.Should().BeTrue();
        operation.EditOperation.Kind.Should().Be(PdfEditOperationKind.TypewriterText);
    }

    [Fact]
    public void WithTextAndBounds_PreserveOperationIdentity()
    {
        var operation = PdfTypewriterTextOperation.Create(
            1,
            new PdfRectangle(0, 0, 100, 20),
            "before");
        var newBounds = new PdfRectangle(10, 10, 130, 40);

        var updated = operation.WithText("after").WithBounds(newBounds);

        updated.Id.Should().Be(operation.Id);
        updated.Text.Should().Be("after");
        updated.Bounds.Should().Be(newBounds);
        operation.Text.Should().Be("before");
    }

    [Fact]
    public void Apply_FlattensTextIntoPageContentAndMarksApplied()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var operation = PdfTypewriterTextOperation.Create(
            1,
            new PdfRectangle(40, 250, 260, 290),
            "Office worker note");

        var applied = PdfTypewriterTextApplier.Apply(document, operation);

        applied.Status.Should().Be(PdfEditOperationStatus.Applied);
        document.GetPage(1).Text.Should().Contain("Office worker note");
    }

    [Fact]
    public void Apply_SurvivesSaveAndReopenAsFlatText()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var operation = PdfTypewriterTextOperation.Create(
            1,
            new PdfRectangle(40, 250, 260, 290),
            "Saved typewriter text");

        PdfTypewriterTextApplier.Apply(document, operation);

        using var reopened = PdfDocument.Open(document.SaveToBytes());
        reopened.GetPage(1).Text.Should().Contain("Saved typewriter text");
    }

    [Fact]
    public void Apply_SkipsEmptyText()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var operation = PdfTypewriterTextOperation.Create(
            1,
            new PdfRectangle(40, 250, 260, 290),
            "   ");

        var applied = PdfTypewriterTextApplier.Apply(document, new[] { operation });

        applied.Should().BeEmpty();
        document.GetPage(1).Text.Should().BeEmpty();
    }
    /// <summary>
    /// #1671: text the typewriter font cannot represent used to be flattened
    /// into the page as '?'. It is refused, and — because each edit is flushed to
    /// its page as it is applied — before ANY edit is drawn, so a refusal never
    /// leaves the earlier edits baked into a document the save then abandons.
    /// </summary>
    [Fact]
    public void Apply_TextOutsideTheFontEncoding_IsRefused_BeforeAnyEditIsDrawn()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var fine = PdfTypewriterTextOperation.Create(1, new PdfRectangle(40, 250, 260, 290), "Fine first edit");
        var bad = PdfTypewriterTextOperation.Create(1, new PdfRectangle(40, 150, 260, 190), "Łukasz Дмитрий");

        var act = () => PdfTypewriterTextApplier.Apply(document, new[] { fine, bad });

        act.Should().Throw<ArgumentException>().Which.Message.Should().Contain("U+0141").And.Contain("page 1");
        document.GetPage(1).Text.Should().BeEmpty("the first edit must not have been drawn");
    }

    [Fact]
    public void Apply_Latin1AccentedText_StillFlattens()
    {
        using var document = PdfDocument.CreateNew();
        document.Pages.AddBlank(300, 400);
        var operation = PdfTypewriterTextOperation.Create(1, new PdfRectangle(40, 250, 260, 290), "José Müller");

        PdfTypewriterTextApplier.Apply(document, operation);

        document.GetPage(1).Text.Should().Contain("José Müller");
    }
}
