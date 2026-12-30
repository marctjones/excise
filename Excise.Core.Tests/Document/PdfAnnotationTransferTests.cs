using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Document;

/// <summary>Moving a placed annotation (#2752) and copying one to a page (#2643).</summary>
public class PdfAnnotationTransferTests
{
    private static PdfDocument NewDocument(int rotation = 0)
    {
        var document = PdfDocument.CreateNew();
        document.Pages.AddBlank();
        document.Pages.AddBlank();
        foreach (var number in new[] { 1, 2 })
            document.GetPage(number).Dictionary.SetInt("Rotate", rotation);
        return document;
    }

    private static PdfAnnotation Add(PdfDocument document, string kind) => kind switch
    {
        "Line" => document.AddLineAnnotation(1, 100, 100, 200, 150),
        "Ink" => document.AddInkAnnotation(1, [[(100, 100), (150, 180)], [(120, 100), (170, 140)]]),
        "Polygon" => document.AddPolygonAnnotation(1, [(100, 100), (200, 100), (150, 180)]),
        "PolyLine" => document.AddPolyLineAnnotation(1, [(100, 100), (200, 100), (150, 180)]),
        "Square" => document.AddSquareAnnotation(1, new PdfRectangle(100, 100, 200, 150)),
        "Circle" => document.AddCircleAnnotation(1, new PdfRectangle(100, 100, 200, 150)),
        "FreeText" => document.AddFreeTextAnnotation(1, new PdfRectangle(100, 100, 200, 150), "Words"),
        "Text" => document.AddTextAnnotation(1, new PdfRectangle(100, 100, 117, 117), "A note", author: "Ann", popupRect: new PdfRectangle(100, 100, 117, 117)),
        _ => document.AddStampAnnotation(1, new PdfRectangle(100, 100, 200, 150), "Approved"),
    };

    public static TheoryData<string> Kinds() =>
        new("Line", "Ink", "Polygon", "PolyLine", "Square", "Circle", "FreeText", "Text", "Stamp");

    /// <summary>Every number that says where the annotation is, in order.</summary>
    private static double[] Places(PdfDocument document, PdfAnnotation annotation)
    {
        IEnumerable<double> Numbers(PdfObject value) => document.Resolve(value) switch
        {
            PdfArray array => array.SelectMany(Numbers),
            var number => [number.GetNumber()],
        };
        return new[] { "Rect", "L", "Vertices", "InkList" }
            .Select(annotation.RawDictionary.GetOptional).OfType<PdfObject>().SelectMany(Numbers).ToArray();
    }

    private static void ShouldBeMoved(double[] now, double[] before, double dx, double dy)
    {
        now.Should().HaveCount(before.Length);
        for (var i = 0; i < now.Length; i++)
            now[i].Should().BeApproximately(before[i] + (i % 2 == 0 ? dx : dy), 0.001);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Move_TakesEveryPointAlong_AndBackAgain(string kind)
    {
        using var document = NewDocument();
        var annotation = Add(document, kind);
        var before = Places(document, annotation);
        var place = AnnotationGeometry.Read(document, annotation);

        place.MovedBy(30, -20).MoveTo(annotation);
        ShouldBeMoved(Places(document, annotation), before, 30, -20);

        place.MoveTo(annotation);
        ShouldBeMoved(Places(document, annotation), before, 0, 0);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Paste_IntoAnotherDocument_BringsTheAnnotationWhereItWas(string kind)
    {
        using var source = NewDocument();
        var original = Add(source, kind);
        var copied = PdfAnnotationTransfer.Copy(source, 1, original, withReplies: false);

        using var target = NewDocument();
        PdfAnnotationTransfer.Paste(target, 2, copied).Should().NotBeNull();

        using var saved = PdfDocument.Open(target.SaveToBytes());
        saved.GetPage(1).GetAnnotations().Should().BeEmpty();
        var pasted = saved.GetPage(2).GetAnnotations().Single(a => a.Subtype != PdfAnnotationSubtype.Popup);
        pasted.Subtype.Should().Be(original.Subtype);
        pasted.Contents.Should().Be(original.Contents);
        pasted.Author.Should().Be(original.Author);
        pasted.HasAppearance.Should().BeTrue("other readers draw it from its appearance");
        pasted.PopupRect.HasValue.Should().Be(original.PopupRect.HasValue);
        pasted.Name.Should().NotBe(original.Name, "a name is for one annotation");
        ShouldBeMoved(Places(saved, pasted), Places(source, original), 0, 0);
    }

    [Fact]
    public void Paste_StepsClearOfCopiesAlreadyThere()
    {
        using var document = NewDocument();
        var copied = PdfAnnotationTransfer.Copy(document, 1, Add(document, "Stamp"), withReplies: false);

        PdfAnnotationTransfer.Paste(document, 1, copied)!.Rect.Should().Be(new PdfRectangle(112, 88, 212, 138));
        PdfAnnotationTransfer.Paste(document, 1, copied)!.Rect.Should().Be(new PdfRectangle(124, 76, 224, 126));
    }

    [Fact]
    public void Paste_AtAPoint_KeepsItOnThePage()
    {
        using var document = NewDocument();
        var copied = PdfAnnotationTransfer.Copy(document, 1, Add(document, "Stamp"), withReplies: false);

        PdfAnnotationTransfer.Paste(document, 1, copied, (300, 400))!.Rect.Should().Be(new PdfRectangle(250, 375, 350, 425));
        PdfAnnotationTransfer.Paste(document, 1, copied, (2, 3))!.Rect.Should().Be(new PdfRectangle(0, 0, 100, 50));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Paste_OntoATurnedPage_StaysUpright(int rotation)
    {
        using var source = NewDocument();
        var copied = PdfAnnotationTransfer.Copy(source, 1, Add(source, "Stamp"), withReplies: false);

        using var target = NewDocument(rotation);
        var pasted = PdfAnnotationTransfer.Paste(target, 1, copied)!;

        (pasted.Rect.Width, pasted.Rect.Height).Should().Be(rotation == 180 ? (100, 50) : (50, 100));
        // The same turn a signature picture gets when it is placed on such a page.
        var expected = new PdfStream(new PdfDictionary(), []);
        PdfSignaturePictures.KeepUpright(expected, rotation);
        Matrix(target, pasted).Should().Equal(((PdfArray)expected.GetOptional("Matrix")!).Select(v => v.GetNumber()));

        // And back: copied from there, it is as it was.
        var again = PdfAnnotationTransfer.Copy(target, 1, pasted, withReplies: false);
        Matrix(source, PdfAnnotationTransfer.Paste(source, 2, again)!).Should().Equal(1, 0, 0, 1, 0, 0);

        static double[] Matrix(PdfDocument document, PdfAnnotation annotation) =>
            ((PdfArray)((PdfStream)document.Resolve(
                ((PdfDictionary)document.Resolve(annotation.RawDictionary.GetOptional("AP")!)).GetOptional("N")!)).GetOptional("Matrix")!)
            .Select(v => Math.Abs(v.GetNumber()) < 1e-9 ? 0 : v.GetNumber()).ToArray();
    }

    [Fact]
    public void Cut_TakesTheReplies_AndCopyLeavesThem()
    {
        using var document = NewDocument();
        var note = Add(document, "Text");
        var reply = document.AddReply(1, note, "An answer", "Bob");
        document.AddReply(1, reply, "And another", "Ann");

        using var target = NewDocument();
        PdfAnnotationTransfer.Paste(target, 1, PdfAnnotationTransfer.Copy(document, 1, note, withReplies: false));
        PdfAnnotationTransfer.Paste(target, 2, PdfAnnotationTransfer.Copy(document, 1, note, withReplies: true));

        Comments(1).Should().ContainSingle();
        var thread = Comments(2);
        thread.Select(a => a.Contents).Should().Equal("A note", "An answer", "And another");
        target.Resolve(thread[1].RawDictionary.GetOptional("IRT")!).Should().BeSameAs(thread[0].RawDictionary);
        target.Resolve(thread[2].RawDictionary.GetOptional("IRT")!).Should().BeSameAs(thread[1].RawDictionary);

        PdfAnnotation[] Comments(int page) =>
            target.GetPage(page).GetAnnotations().Where(a => a.Subtype == PdfAnnotationSubtype.Text).ToArray();
    }

    [Fact]
    public void Copy_LeavesTheRestOfTheDocumentBehind()
    {
        using var document = NewDocument();
        var stamp = Add(document, "Stamp");
        stamp.SetAnnotationLocked(true);
        var secret = document.AddIndirectObject(new PdfDictionary { ["Words"] = new PdfString("KEEP-THIS-HERE") });
        stamp.RawDictionary["OC"] = secret;
        stamp.RawDictionary["A"] = new PdfDictionary { ["S"] = new PdfName("JavaScript"), ["JS"] = new PdfString("KEEP-THIS-HERE") };
        document.GetPage(1).Dictionary["PieceInfo"] = secret;

        var copied = PdfAnnotationTransfer.Copy(document, 1, stamp, withReplies: true);

        Encoding.Latin1.GetString(copied).Should().NotContain("KEEP-THIS-HERE");
        using var target = NewDocument();
        var pasted = PdfAnnotationTransfer.Paste(target, 1, copied)!;
        pasted.IsLocked.Should().BeFalse("the lock was for the one its author placed");
        pasted.RawDictionary.GetOptional("A").Should().BeNull();
    }

    [Fact]
    public void MarkupOfWordsAndForeignClipboards_AreNotPasted()
    {
        using var document = NewDocument();
        var highlight = document.AddHighlightAnnotation(1, new PdfRectangle(100, 100, 200, 120), "x");
        PdfAnnotationTransfer.CanCopy(highlight).Should().BeFalse();
        FluentCopy(highlight).Should().Throw<ArgumentException>();

        PdfAnnotationTransfer.Paste(document, 2, document.SaveToBytes()).Should().BeNull("only a highlight is in it");
        document.GetPage(2).GetAnnotations().Should().BeEmpty();

        Action FluentCopy(PdfAnnotation a) => () => PdfAnnotationTransfer.Copy(document, 1, a, false);
    }

    /// <summary>A certificate signature is a form field, so it is neither copied nor moved.</summary>
    [Fact]
    public void ACertificateSignature_IsNotAnObjectToCopyOrMove()
    {
        using var document = NewDocument();
        var widget = new PdfDictionary
        {
            ["Type"] = new PdfName("Annot"), ["Subtype"] = new PdfName("Widget"), ["FT"] = new PdfName("Sig"),
            ["Rect"] = PdfArray.FromRectangle(100, 100, 200, 150),
        };
        var annotation = PdfAnnotationAuthoring.AttachAnnotation(document, 1, widget);

        PdfAnnotationTransfer.CanCopy(annotation).Should().BeFalse();
        PdfAnnotationTransfer.CanMove(annotation).Should().BeFalse();
    }
}
