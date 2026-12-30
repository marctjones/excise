using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>
/// The comment list read from a document (#2372): threads by /IRT, review states by /State
/// (ISO 32000-2 §12.5.6.2 and §12.5.6.3), and the reply and state annotations excise writes.
/// </summary>
public class PdfCommentInventoryTests
{
    private static readonly PdfRectangle Box = new(72, 600, 200, 620);

    private static PdfDocument NewDocument(int pages = 1)
    {
        var document = PdfDocument.CreateNew();
        for (var i = 0; i < pages; i++)
            document.Pages.AddBlank();
        return document;
    }

    private static PdfDocument Reopen(PdfDocument document) => PdfDocument.Open(document.SaveToBytes());

    private static PdfDictionary RawNote(PdfObject? irt, string contents, Action<PdfDictionary>? more = null)
    {
        var note = new PdfDictionary();
        note.SetName("Type", "Annot");
        note.SetName("Subtype", "Text");
        note["Rect"] = PdfArray.FromRectangle(72, 600, 90, 618);
        note.SetString("Contents", contents);
        if (irt != null) note["IRT"] = irt;
        more?.Invoke(note);
        return note;
    }

    private static void Attach(PdfDocument document, params PdfObject[] annotations)
    {
        var annots = new PdfArray();
        foreach (var annotation in annotations) annots.Add(annotation);
        document.GetPage(1).Dictionary["Annots"] = annots;
    }

    [Fact]
    public void Comments_AreMarkupAnnotationsInPageOrder_WithoutLinksPopupsOrRedactMarks()
    {
        using var document = NewDocument(2);
        document.AddHighlightAnnotation(2, Box, "second page");
        document.AddTextAnnotation(1, Box, "a note", author: "Ann", popupRect: Box);
        document.AddSquareAnnotation(1, Box, "a square");
        var mark = RawNote(null, "mark");
        mark.SetName("Subtype", "Redact");
        ((PdfArray)document.Resolve(document.GetPage(2).Dictionary["Annots"])).Add(document.AddIndirectObject(mark));

        using var reopened = Reopen(document);
        var inventory = PdfCommentInventory.Read(reopened);

        inventory.Comments.Select(c => (c.Locator.PageNumber, c.Annotation.Contents)).Should().Equal(
            (1, "a note"), (1, "a square"), (2, "second page"));
        inventory.Comments[0].Annotation.Author.Should().Be("Ann");
        inventory.RedactMarkCount.Should().Be(1);
    }

    [Fact]
    public void Replies_ThreadUnderTheirParent_AndSurviveASave()
    {
        using var document = NewDocument();
        var note = document.AddTextAnnotation(1, Box, "question");
        var answer = document.AddReply(1, note, "answer", "Bob");
        document.AddReply(1, answer, "thanks");

        using var reopened = Reopen(document);
        var root = PdfCommentInventory.Read(reopened).Comments.Should().ContainSingle().Subject;

        root.Annotation.Contents.Should().Be("question");
        var reply = root.Replies.Should().ContainSingle().Subject;
        reply.Annotation.Contents.Should().Be("answer");
        reply.Annotation.Author.Should().Be("Bob");
        reply.Annotation.IsThreadedReply.Should().BeTrue();
        reply.Replies.Should().ContainSingle().Which.Annotation.RawDictionary.ContainsKey("T")
            .Should().BeFalse("no author was given (#2509)");
    }

    [Fact]
    public void ReviewState_IsTheLastOneSet_AndIsNotListedAsAReply()
    {
        using var document = NewDocument();
        var note = document.AddTextAnnotation(1, Box, "fix this");
        document.SetReviewState(1, note, PdfReviewState.Rejected, "Ann");
        document.SetReviewState(1, note, PdfReviewState.Accepted, "Ann");

        using var reopened = Reopen(document);
        var root = PdfCommentInventory.Read(reopened).Comments.Should().ContainSingle().Subject;

        root.State.Should().Be(PdfReviewState.Accepted);
        root.StateAuthor.Should().Be("Ann");
        root.Replies.Should().BeEmpty();

        // §12.5.6.3: an author's later state replies to that author's earlier one.
        var states = reopened.GetPage(1).GetAnnotations().Where(a => a.RawDictionary.ContainsKey("State")).ToList();
        reopened.Resolve(states[1].RawDictionary["IRT"]).Should().BeSameAs(states[0].RawDictionary);
        states.Should().OnlyContain(a => a.Flags.HasFlag(PdfAnnotationFlags.Hidden));
    }

    [Fact]
    public void ReviewState_None_ClearsTheState_AndMarkedIsNotAReviewState()
    {
        using var document = NewDocument();
        var note = document.AddTextAnnotation(1, Box, "fix this");
        document.SetReviewState(1, note, PdfReviewState.Completed);
        document.SetReviewState(1, note, PdfReviewState.None);
        var noteRef = document.GetReferenceTo(note.RawDictionary)!;
        ((PdfArray)document.Resolve(document.GetPage(1).Dictionary["Annots"])).Add(RawNote(noteRef, "Marked", d =>
        {
            d.SetString("StateModel", "Marked");
            d.SetString("State", "Marked");
        }));

        var root = PdfCommentInventory.Read(document).Comments.Should().ContainSingle().Subject;
        root.State.Should().Be(PdfReviewState.None);
        root.Replies.Should().BeEmpty();
    }

    [Fact]
    public void AGroupsSubordinate_BelongsToItsPrimary()
    {
        using var document = NewDocument();
        var primary = document.AddIndirectObject(RawNote(null, "replace with"));
        Attach(document, primary, RawNote(primary, "struck", d => d.SetName("RT", "Group")));

        PdfCommentInventory.Read(document).Comments.Should().ContainSingle()
            .Which.Annotation.Contents.Should().Be("replace with");
        document.GetPage(1).GetAnnotations()[1].IsReply.Should().BeFalse();
    }

    [Fact]
    public void RepliesInACycle_AndToAMissingParent_AreStillListed()
    {
        using var document = NewDocument();
        var a = RawNote(null, "a");
        var aRef = document.AddIndirectObject(a);
        var bRef = document.AddIndirectObject(RawNote(aRef, "b"));
        a["IRT"] = bRef;
        Attach(document, aRef, bRef, RawNote(new PdfReference(9999, 0), "orphan"));

        PdfCommentInventory.Read(document).Comments.Select(c => c.Annotation.Contents)
            .Should().Equal("a", "b", "orphan");
    }

    [Fact]
    public void AnAnnotationWrittenDirectlyInAnnots_CanBeRepliedTo()
    {
        using var document = NewDocument();
        Attach(document, RawNote(null, "inline"));
        document.AddReply(1, document.GetPage(1).GetAnnotations()[0], "answer");

        using var reopened = Reopen(document);
        PdfCommentInventory.Read(reopened).Comments.Should().ContainSingle()
            .Which.Replies.Should().ContainSingle();
    }

    [Fact]
    public void RemovingAThread_TakesItsRepliesAndStates_AndLeavesOtherComments()
    {
        using var document = NewDocument();
        var note = document.AddTextAnnotation(1, Box, "question", popupRect: Box);
        var other = document.AddTextAnnotation(1, Box, "other");
        document.AddReply(1, document.AddReply(1, note, "answer"), "nested");
        document.SetReviewState(1, note, PdfReviewState.Accepted);
        document.AddReply(1, other, "kept");

        document.RemoveAnnotationThread(1, note).Should().BeTrue();

        document.GetPage(1).GetAnnotations().Select(a => a.Contents).Should().Equal("other", "kept");
        document.RemoveAnnotationThread(1, note).Should().BeFalse("it is no longer on the page");
    }

    [Fact]
    public void ALocator_FindsTheAnnotationAgainAfterASave_AndByPositionWhenRenamed()
    {
        using var document = NewDocument();
        document.AddLinkForLocatorTest();
        var note = document.AddTextAnnotation(1, Box, "find me");
        var locator = PdfAnnotationLocator.For(document, 1, note);

        using var reopened = Reopen(document);
        locator.Find(reopened)!.Contents.Should().Be("find me");
        (locator with { Name = "gone" }).Find(reopened)!.Contents.Should().Be("find me");
        (locator with { Index = 0 }).Find(reopened)!.Contents.Should().Be("find me", "the name says which one");
        (locator with { PageNumber = 2 }).Find(reopened).Should().BeNull();

        PdfCommentInventory.Read(reopened).Comments[0].Locator.Should().Be(
            locator, "the comment list counts the annotations it does not parse");
    }
}

file static class LocatorTestExtensions
{
    /// <summary>A link before the note, so the note's position is not its position among comments.</summary>
    public static void AddLinkForLocatorTest(this PdfDocument document)
    {
        var link = new PdfDictionary();
        link.SetName("Subtype", "Link");
        link["Rect"] = PdfArray.FromRectangle(0, 0, 10, 10);
        document.GetPage(1).Dictionary["Annots"] = new PdfArray(document.AddIndirectObject(link));
    }
}
