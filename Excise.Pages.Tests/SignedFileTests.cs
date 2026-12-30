using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Signatures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>Highlights and notes in signed files: docs/PDF.md 2.8 of Rackmac.</summary>
public sealed class SignedFileTests : IDisposable
{
    private const string Highlight =
        """{"do":"highlight","mark":"new-1","page":0,"boxes":[[72,60,180,75]],"color":"#ffe600","text":"","when":"2026-12-29T14:05:00Z"}""";
    private const string Note =
        """{"do":"note","mark":"new-2","page":1,"x":300,"y":96,"text":"Is this the old address?","author":"B. Lane"}""";
    private const string NewText = """{"do":"set-mark","mark":"9-0","text":"Second words"}""";
    private const string Removal = """{"do":"remove-mark","mark":"9-0"}""";

    private static readonly Lazy<X509Certificate2> Ann = new(() => SigningCertificateFactory.CreateSelfSigned("Ann Lee"));

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-pages-{Guid.NewGuid():N}.pdf");

    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData(null, false)]
    [InlineData(3, false)]
    [InlineData(null, true)]
    [InlineData(3, true)]
    public void WhereTheSignatureAllowsMarks_TheyAreAddedToTheEnd_AndItStaysValid(int? permission, bool isListOnItsOwn)
    {
        var signed = Signed(permission, isListOnItsOwn);
        using var program = new Conversation();
        program.Open(signed)["changes"].GetRawText().Should().Be("""["highlight","note"]""");

        var answer = program.Change(Highlight, Note, NewText);

        answer.Error.Should().BeNull(program.Log);
        answer["signatures"].GetString().Should().Be("kept");
        answer["changed"].GetRawText().Should().Be("[0,1]");
        var saved = program.Ask("""{"ask":"save"}""");
        saved["signatures"].GetString().Should().Be("kept");
        saved.Rest.AsSpan(0, signed.Length).SequenceEqual(signed).Should().BeTrue("a signed byte may not move");
        IsIntact(saved.Rest).Should().BeTrue();

        using var again = Conversation.About(saved.Rest);
        foreach (var page in new[] { 0, 1 })
            again.Picture(page).Should().Equal(program.Picture(page));
        Texts(again, 0).Should().Equal("Second words", "On a line", "");
        Texts(again, 1).Should().Equal("Is this the old address?");
        OtherProgramReads(saved.Rest).Should().Contain("Second words").And.Contain("/Highlight").And.NotContain("First words");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void WhereTheSignatureForbidsMarks_ThePersonIsToldFirst_AndTheOldWordsAreGone(int permission)
    {
        var signed = Signed(permission);
        using var program = Conversation.About(signed);

        program.Change()["signatures"].GetString().Should().Be("kept");
        program.Change(Removal)["signatures"].GetString().Should().Be("broken");

        var saved = program.Ask("""{"ask":"save"}""");
        saved["signatures"].GetString().Should().Be("broken");
        saved.Json.TryGetProperty("old-content", out _).Should().BeFalse();
        RawPdf.Text(saved.Rest).Should().NotContain("First words");
        IsIntact(saved.Rest).Should().BeFalse();

        program.Change()["signatures"].GetString().Should().Be("kept", "undoing it leaves the file as it was");
        program.Saved().Should().Equal(signed);
    }

    [Theory]
    [InlineData(true, NewText)]
    [InlineData(true, Removal)]
    [InlineData(true, """{"do":"remove-mark","mark":"p0-2"}""")]
    [InlineData(false, """{"do":"set-mark","mark":"9-0","color":"#0000ff"}""")]
    [InlineData(false, """{"do":"set-mark","mark":"9-0","text":"First words"}""")]
    [InlineData(false, Note)]
    [InlineData(false, Note, """{"do":"set-mark","mark":"new-2","text":"Other"}""")]
    [InlineData(false, Note, """{"do":"remove-mark","mark":"new-2"}""")]
    public void OldContent_IsSaid_WhenWordsOfTheFileWereTakenAway(bool isSaid, params string[] changes)
    {
        using var program = Conversation.About(Signed());

        program.Change(changes).Error.Should().BeNull(program.Log);

        var saved = program.Ask("""{"ask":"save"}""");
        saved.Json.TryGetProperty("old-content", out var old).Should().Be(isSaid);
        if (isSaid)
            old.GetBoolean().Should().BeTrue();
        IsIntact(saved.Rest).Should().BeTrue();
        using var again = Conversation.About(saved.Rest);
        again.Picture().Should().Equal(program.Picture());
        foreach (var page in new[] { 0, 1 })
            Texts(again, page).Should().Equal(Texts(program, page));
    }

    [Fact]
    public void ANewMarkThatWasTakenOutAgain_IsNotInTheFile()
    {
        using var program = Conversation.About(Signed());

        program.Change(Note, """{"do":"remove-mark","mark":"new-2"}""");

        RawPdf.Text(program.Saved()).Should().NotContain("Is this the old address?").And.NotContain("B. Lane");
    }

    [Fact]
    public void MarksInAnObjectStream_AreChangedToo()
    {
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /AcroForm << /SigFlags 3 /Fields [8 0 R] >> >>");
        pdf.SetObjectStream(20, "", (3, RawPdf.Page("/Annots 10 0 R")), (10, "[8 0 R 9 0 R]"),
            (9, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /T (Ann) /Contents (First words) >>"));
        pdf.Set(8, "<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature) /Rect [0 0 0 0] /V 11 0 R /P 3 0 R >>");
        pdf.Set(11, "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /Name (Ann) /ByteRange [0 10 20 10] /Contents <00> >>");
        var file = pdf.Build();
        using var program = Conversation.About(file);

        program.Change(NewText, Highlight)["signatures"].GetString().Should().Be("kept", program.Log);

        var saved = program.Saved();
        saved.AsSpan(0, file.Length).SequenceEqual(file).Should().BeTrue();
        using var again = Conversation.About(saved);
        Texts(again, 0).Should().Equal("Second words", "");
        OtherProgramReads(saved).Should().Contain("Second words");
    }

    [Fact]
    public void ADamagedSignedFile_IsWrittenAnew_AndThePersonIsTold()
    {
        // Without its last section it opens only by a scan for its objects.
        var signed = Signed();
        var text = RawPdf.Text(signed);
        var damaged = signed[..text.LastIndexOf("startxref", StringComparison.Ordinal)];
        using var program = Conversation.About(damaged);

        var answer = program.Change(Highlight);

        answer.Error.Should().BeNull(program.Log);
        answer["signatures"].GetString().Should().Be("broken");
        program.Ask("""{"ask":"save"}""")["signatures"].GetString().Should().Be("broken");
    }

    [Fact]
    public void AfterAWrongChange_TheListBeforeStillHolds_AndIsAddedToTheEnd()
    {
        var signed = Signed();
        using var program = Conversation.About(signed);

        program.Change(NewText, """{"do":"remove-mark","mark":"99-0"}""").Fault.Should().Be("1 no-such-mark");
        program.Saved().Should().Equal(signed);
        program.Change(NewText).Error.Should().BeNull(program.Log);
        program.Change(NewText, Highlight, """{"do":"remove-mark","mark":"99-0"}""").Fault.Should().Be("2 no-such-mark");

        Texts(program, 0).Should().Equal("Second words", "On a line");
        IsIntact(program.Saved()).Should().BeTrue();
    }

    [Theory]
    [InlineData(null, false, "kept")]
    [InlineData(3, false, "broken")]
    [InlineData(3, true, "kept")]
    public void APdfA_StaysOne_AndWhatThatTakesMayBeMoreThanTheSignatureAllows(int? permission, bool saysWhatColorsMean, string signatures)
    {
        const string claim = """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about=""
              xmlns:pdfaid="http://www.aiim.org/pdfa/ns/id/" pdfaid:part="2" pdfaid:conformance="B"/></rdf:RDF></x:xmpmeta>
            """;
        using var program = Conversation.About(Signed(permission, metadata: claim, prepare: document =>
        {
            if (saysWhatColorsMean)
                document.AddHighlightAnnotation(2, new PdfRectangle(72, 500, 200, 520));
        }));

        program.Change(Highlight)["signatures"].GetString().Should().Be(signatures, program.Log);

        var saved = program.Saved();
        IsIntact(saved).Should().Be(signatures == "kept");
        using var document = PdfDocument.Open(saved);
        RawPdf.Text(saved).Should().Contain("pdfaid:part");
        document.Catalog.ContainsKey("OutputIntents").Should().BeTrue();
    }

    private static List<string?> Texts(Conversation program, int page) =>
        [.. program.Marks(page)["marks"].EnumerateArray().Select(mark => mark.GetProperty("text").GetString())];

    private bool IsIntact(byte[] file)
    {
        File.WriteAllBytes(_path, file);
        return new SignatureVerificationService().VerifySignatures(_path).Should().ContainSingle().Which.ByteRangeIntegrityValid;
    }

    private string OtherProgramReads(byte[] file)
    {
        File.WriteAllBytes(_path, file);
        try
        {
            using var process = Process.Start(new ProcessStartInfo("mutool", ["show", _path, "pages/1/Annots/*"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            })!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            error.Result.Should().NotContain("repair");
            return output;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OracleTools.Require(false, "mutool not installed");
            throw;
        }
    }

    /// <summary>Two pages, signed by Ann, with a note (9) and an underline written in the page's list.</summary>
    /// <param name="permission">DocMDP's: 1 nothing, 2 filling in and signing, 3 comments too.</param>
    private static byte[] Signed(int? permission = null, bool isListOnItsOwn = false, string? metadata = null, Action<PdfDocument>? prepare = null)
    {
        const string list = """
            [8 0 R 9 0 R << /Type /Annot /Subtype /Underline /Rect [72 500 200 520] /QuadPoints [72 520 200 520 72 500 200 500] /Contents (On a line) >>]
            """;
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] >> {(metadata == null ? "" : "/Metadata 12 0 R")} >>");
        if (metadata != null)
            pdf.SetStream(12, "/Type /Metadata /Subtype /XML", metadata);
        pdf.Set(2, "<< /Type /Pages /Kids [3 0 R 7 0 R] /Count 2 >>");
        pdf.Set(3, RawPdf.Page($"/Annots {(isListOnItsOwn ? "10 0 R" : list)}"));
        if (isListOnItsOwn)
            pdf.Set(10, list);
        pdf.Set(7, RawPdf.Page());
        pdf.Set(8, "<< /Type /Annot /Subtype /Widget /FT /Sig /T (Signature) /Rect [0 0 0 0] /P 3 0 R >>");
        pdf.Set(9, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /T (Ann) /Contents (First words) >>");
        using var document = PdfDocument.Open(pdf.Build());
        if (permission is { } limit)
        {
            var parameters = new PdfDictionary { ["Action"] = new PdfName("Include"), ["Fields"] = new PdfArray() };
            parameters.SetInt("P", limit);
            document.GetAcroForm()!.FindField("Signature")!.RawDictionary["Lock"] = parameters;
        }
        prepare?.Invoke(document);
        return new SignatureApplicationService().SignDocument(document, Ann.Value, new SignatureApplicationOptions { FieldName = "Signature" });
    }
}
