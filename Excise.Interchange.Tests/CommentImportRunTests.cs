using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Interchange;
using Excise.Core.Primitives;
using Xunit;

namespace Excise.Core.Tests.Interchange;

/// <summary>How an import of comments tells names apart and ties replies to what they answer.</summary>
public sealed class CommentImportRunTests
{
    [Fact]
    public void AReplyThatComesBeforeItsComment_IsTiedToIt()
    {
        using var document = OnePage();
        using var file = File(Comment("reply", "Yes", answers: "note"), Comment("note", "Look"));

        CommentImport.Apply(document, file).Problems.Should().BeEmpty();

        var thread = PdfCommentInventory.Read(document).Comments.Should().ContainSingle().Subject;
        thread.Annotation.Contents.Should().Be("Look");
        thread.Replies.Should().ContainSingle().Which.Annotation.Contents.Should().Be("Yes");
    }

    /// <summary>The page's comments are read before the import adds its own, which carry a name of ours.</summary>
    [Fact]
    public void ACommentWithoutAName_IsNotTakenForOneThePageHad()
    {
        using var document = OnePage();
        using var file = File(Comment(null, "First"), Comment("a", "Second"), Comment("a", "Third"));

        var result = CommentImport.Apply(document, file);

        (result.Comments, result.AlreadyThere).Should().Be((3, 0));
        result.Problems.Should().BeEmpty();
        result.Added.Select(a => a.Name).Should().OnlyHaveUniqueItems().And.ContainSingle(n => n == "a");
    }

    [Fact]
    public void ACommentThatAnswersItself_StandsAlone()
    {
        using var document = OnePage();
        using var file = File(Comment("a", "Loop", answers: "a"));

        CommentImport.Apply(document, file).Problems.Should().ContainSingle().Which.Should().Contain("stands alone");
        document.GetPage(1).GetAnnotations().Single().RawDictionary.ContainsKey("IRT").Should().BeFalse();
    }

    [Fact]
    public void Problems_AreCountedAndSaidInAFixedOrder()
    {
        var problems = new CommentImportProblems { Changed = 1, MissingPages = 2 };
        problems.LeftOut("links");
        problems.LeftOut("form fields");
        problems.LeftOut("links");

        problems.Sentences().Should().Equal(
            "2 comments are for pages this PDF does not have.",
            "1 item not imported: form fields.",
            "2 items not imported: links.",
            "A comment in the file differs from the same comment in the PDF. Both are kept.");
    }

    private static PdfDocument OnePage()
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        return document;
    }

    private static FormsDataFile File(params PdfDictionary[] comments)
    {
        var file = new FormsDataFile();
        file.Annotations.AddRange(comments.Select(c => new FormsDataAnnotation(0, c)));
        return file;
    }

    private static PdfDictionary Comment(string? name, string contents, string? answers = null)
    {
        var comment = new PdfDictionary
        {
            ["Subtype"] = new PdfName("Text"),
            ["Rect"] = new PdfArray(new PdfInteger(10), new PdfInteger(700), new PdfInteger(30), new PdfInteger(720)),
        };
        comment.SetString("Contents", contents);
        if (name != null) comment.SetString("NM", name);
        if (answers != null) comment.SetString("IRT", answers);
        return comment;
    }
}
