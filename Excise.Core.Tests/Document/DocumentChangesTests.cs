using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Back = Excise.TestSupport.RemovedPageBackReference;
using F = Excise.TestSupport.RemovedPageFixtures;

namespace Excise.Core.Tests.Document;

/// <summary>
/// #2664: changes captured from an open document and put over the same file again must save as the
/// document they came from would have. The two saved files are compared object by object.
/// </summary>
public sealed class DocumentChangesTests
{
    private static readonly PdfRectangle Box = new(72, 500, 200, 540);

    public static TheoryData<string, string> Edits()
    {
        var data = new TheoryData<string, string>();
        foreach (var edit in new[]
                 {
                     "rotate", "remove page", "move page", "blank page", "crop", "note", "delete note",
                     "picture", "field", "new field", "title", "content", "nested array", "font",
                 })
        {
            data.Add(edit, "1.4"); // classic cross-reference table
            data.Add(edit, "1.7"); // object streams
        }
        return data;
    }

    private static void Edit(PdfDocument document, string edit)
    {
        switch (edit)
        {
            case "rotate": document.GetPage(1).Rotation = 90; break;
            case "remove page": document.Pages.RemoveAt(1); break;
            case "move page": document.Pages.Move(0, 2); break;
            case "blank page": document.Pages.InsertBlank(1, 300, 400); break;
            case "crop": document.GetPage(1).CropBox = Box; break;
            case "note": document.AddTextAnnotation(1, Box, "a note (with brackets) \\ and é", popupRect: Box); break;
            case "delete note": document.RemoveAnnotation(2, document.GetPage(2).GetAnnotations()[0]).Should().BeTrue(); break;
            case "picture": document.AddImageStampAnnotation(1, Box, new byte[4 * 4 * 3], 4, 4, alphaPixels: new byte[16]); break;
            case "field": document.GetAcroForm()!.FindField("field")!.SetValue("typed answer"); break;
            case "new field": document.AddTextField(1, Box, "Added", "value"); break;
            case "title": document.SetTitle("New title"); break;
            case "content": document.GetPage(1).SetContentStreamBytes("BT /F1 12 Tf 72 700 Td (NEW) Tj ET"u8.ToArray()); break;
            // An edit inside an object that leaves the object itself untouched.
            case "nested array": ((PdfArray)document.GetPage(1).Dictionary.GetOptional("MediaBox")!)[2] = new PdfInteger(500); break;
            case "font": document.AddFreeTextAnnotation(1, Box, "Plain text"); break;
            default: throw new ArgumentOutOfRangeException(nameof(edit), edit, null);
        }
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public void RestoredChanges_SaveAsTheEditedDocumentWould(string edit, string version)
    {
        var source = Source(version);
        using var edited = PdfDocument.Open(source);
        Edit(edited, edit);

        using var recovered = Restore(source, Captured(edited));

        Objects(recovered.SaveToBytes()).Should().Equal(Objects(edited.SaveToBytes()));
    }

    [Theory]
    [MemberData(nameof(Edits))]
    public void ChangesOfARecoveredDocument_StillHoldTheFirstEdit(string edit, string version)
    {
        var source = Source(version);
        using var edited = PdfDocument.Open(source);
        Edit(edited, edit);
        using var recovered = Restore(source, Captured(edited));
        edited.GetPage(1).UserUnit = 2;
        recovered.GetPage(1).UserUnit = 2;

        using var again = Restore(source, Captured(recovered));

        Objects(again.SaveToBytes()).Should().Equal(Objects(edited.SaveToBytes()));
    }

    [Fact]
    public void AnUneditedDocument_HasNoChangedObjects_AlsoAfterReadingAndPrintingIt()
    {
        foreach (var source in new[] { Source("1.4"), Source("1.7"), Encrypted(Source("1.7")) })
        {
            using var document = PdfDocument.Open(source, new PdfOpenOptions { UserPassword = Password });
            for (var page = 1; page <= document.PageCount; page++)
                _ = document.GetPage(page).Text;
            document.SaveToBytes();

            DocumentChanges.Capture(document).ChangedObjectCount.Should().Be(0);
        }
    }

    [Fact]
    public void OneNote_CapturesAFewObjects_NotTheDocument()
    {
        using var document = PdfDocument.Open(Source("1.7"));
        document.SaveToBytes(); // reads every object
        document.AddTextAnnotation(1, Box, "note");

        DocumentChanges.Capture(document).ChangedObjectCount.Should().BeInRange(1, 4);
    }

    [Fact]
    public void ARemovedPage_IsNotInTheFileSavedAfterRecovery()
    {
        foreach (var back in Enum.GetValues<Back>())
        {
            var source = F.Build(back, "1.7");
            using var edited = PdfDocument.Open(source);
            edited.Pages.RemoveAt(1);

            using var recovered = Restore(source, Captured(edited));
            var saved = recovered.SaveToBytes();

            foreach (var token in F.RemovedTokens(back))
                SavedPdfLeakScanner.FindTerm(saved, token).Should().BeEmpty($"{back}: {token}");
        }
    }

    [Fact]
    public void AnEncryptedDocument_IsRecoveredReadable_AndSavedEncrypted()
    {
        var source = Encrypted(Source("1.7"));
        var options = new PdfOpenOptions { UserPassword = Password };
        using var edited = PdfDocument.Open(source, options);
        edited.AddTextAnnotation(1, Box, "SECRETNOTE");

        using var recovered = PdfDocument.Open(source, options with { Changes = Captured(edited) });
        var saved = recovered.SaveToBytes(recovered.GetReEncryptionOptions(Password));

        SavedPdfLeakScanner.FindTerm(saved, "SECRETNOTE").Should().BeEmpty();
        using var reopened = PdfDocument.Open(saved, options);
        reopened.GetPage(1).GetAnnotations().Select(a => a.Contents).Should().Contain("SECRETNOTE");
        reopened.GetPage(1).Text.Should().Contain(F.KeptOne);
    }

    [Fact]
    public void ACertifiedForm_IsStillStrippedOnTheFirstSaveAfterRecovery()
    {
        var source = Source("1.7");
        using var edited = PdfDocument.Open(source);
        Excise.Core.Document.Signing.CertificationStripper.StripOnEverySave(edited);

        using var recovered = Restore(source, Captured(edited));

        recovered.CertificationRemovals.Should().NotBeNull();
    }

    [Fact]
    public void DamagedOrShortData_IsRefused()
    {
        using var document = PdfDocument.Open(Source("1.7"));
        document.SetTitle("x");
        using var stream = new MemoryStream();
        DocumentChanges.Capture(document).Write(stream);
        var whole = stream.ToArray();

        foreach (var bytes in new byte[][] { [], whole[..^1], whole[..12], [.. "NOTEXCISE"u8, .. whole] })
        {
            using var damaged = new MemoryStream(bytes);
            var read = () => DocumentChanges.Read(damaged);
            read.Should().Throw<InvalidDataException>();
        }
    }

    [Fact]
    public void CopyOfTheSource_IsTheFileTheDocumentWasOpenedFrom()
    {
        var source = Source("1.7");
        using var document = PdfDocument.Open(source);
        document.Pages.RemoveAt(1);
        using var copy = new MemoryStream();

        document.TryCopySourceTo(copy).Should().BeTrue();

        copy.ToArray().Should().Equal(source);
        document.GetPage(1).Text.Should().Contain(F.KeptOne);
    }

    private const string Password = "open me";

    /// <summary>Three pages and a form field. Version 1.7 is saved once first, so its objects are in object streams.</summary>
    private static byte[] Source(string version)
    {
        var source = F.Build(Back.AcroFormWidget, version);
        if (version == "1.4")
            return source;
        using var document = PdfDocument.Open(source);
        return document.SaveToBytes();
    }

    private static byte[] Encrypted(byte[] source)
    {
        using var plain = PdfDocument.Open(source);
        return plain.SaveToBytes(new PdfEncryptionOptions
        {
            UserPassword = Password,
            OwnerPassword = Password,
            Algorithm = PdfEncryptionAlgorithm.Aes256,
        });
    }

    /// <summary>The changes as they come back from a file.</summary>
    private static DocumentChanges Captured(PdfDocument document)
    {
        using var stream = new MemoryStream();
        DocumentChanges.Capture(document).Write(stream);
        stream.Position = 0;
        return DocumentChanges.Read(stream);
    }

    private static PdfDocument Restore(byte[] source, DocumentChanges changes) =>
        PdfDocument.Open(source, new PdfOpenOptions { Changes = changes });

    /// <summary>Every object of a saved file: its number, its text and its stream bytes.</summary>
    private static string[] Objects(byte[] saved)
    {
        using var document = PdfDocument.Open(saved);
        return document.GetAllObjects()
            .Where(o => o.Object is not PdfStream stream || stream.GetDirectNameOrNull("Type") is not ("ObjStm" or "XRef"))
            .OrderBy(o => o.ObjectNumber)
            .Select(o => ChangedObject.From(o.ObjectNumber, o.Generation, o.Object))
            .Select(o => $"{o.Number} {o.Generation} {o.Text} {(o.StreamData == null ? "" : Convert.ToHexString(o.StreamData))}")
            .ToArray();
    }
}
