using System.Diagnostics;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Excise.Core.Signatures;
using Excise.TestSupport;
using Xunit;

namespace Excise.Pages.Tests;

/// <summary>Files that open without a password but restrict their readers: docs/PDF.md 2.8 of Rackmac.</summary>
public sealed class RestrictedFileTests : IDisposable
{
    private const string Highlight =
        """{"do":"highlight","mark":"new-1","page":0,"boxes":[[72,60,180,75]],"color":"#ffe600","text":"","when":"2026-12-29T14:05:00Z"}""";
    private const string Note = """{"do":"note","mark":"new-2","page":0,"x":300,"y":96,"text":"Is this the old address?"}""";
    private const string Removal = """{"do":"remove-mark","mark":"4-0"}""";
    private const string Unrestricted = """{"ask":"save","unrestrict":true}""";
    private const long NoCopyingOrComments = -4 & ~16 & ~32;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-pages-{Guid.NewGuid():N}.pdf");

    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "")]
    [InlineData(PdfEncryptionAlgorithm.Aes256, "owner")]
    [InlineData(PdfEncryptionAlgorithm.Aes128, "owner")]
    public void Marks_AreSavedIntoTheFile_WhichStaysAsRestricted_WithTheSameOwner(PdfEncryptionAlgorithm algorithm, string password)
    {
        using var program = new Conversation();
        var opened = program.Open(Restricted(algorithm), password);
        opened["changes"].GetRawText().Should().Be("""["highlight","note"]""");
        opened["unrestrict"].GetBoolean().Should().BeTrue("the file is restricted, whoever opened it");
        opened["restricted"].GetRawText().Should().Be(password.Length > 0 ? "[]" : """["copy","annotate"]""");

        program.Change(Highlight, Note).Error.Should().BeNull(program.Log);
        // A list that doesn't go on from the one before opens the file again.
        program.Change(Note, Removal).Error.Should().BeNull(program.Log);

        var saved = program.Ask("""{"ask":"save"}""");
        saved.Json.TryGetProperty("unrestricted", out _).Should().BeFalse();
        Qpdf(saved.Rest, "", "--show-encryption", "--check").Should()
            .Contain($"P = {NoCopyingOrComments}").And.Contain("Supplied password is user password");
        Qpdf(saved.Rest, "owner", "--show-encryption", "--check").Should().Contain("Supplied password is owner password");
        using var again = Conversation.About(saved.Rest);
        Texts(again).Should().Equal("Is this the old address?");
        again.Picture().Should().Equal(program.Picture());
    }

    [Theory]
    [InlineData("")]
    [InlineData("owner")]
    public void ACopyWithoutRestrictions_NeedsNoChange_AndHasNoEncryption(string password)
    {
        var file = Restricted(PdfEncryptionAlgorithm.Aes256);
        using var program = Conversation.About(file, password);

        var copy = program.Ask(Unrestricted);

        copy.Error.Should().BeNull(program.Log);
        copy["unrestricted"].GetBoolean().Should().BeTrue();
        copy["signatures"].GetString().Should().Be("none");
        Qpdf(copy.Rest, "", "--show-encryption", "--check").Should().Contain("File is not encrypted");
        using var again = new Conversation();
        var opened = again.Open(copy.Rest);
        opened["restricted"].GetArrayLength().Should().Be(0);
        opened.Json.TryGetProperty("unrestrict", out _).Should().BeFalse();
        Texts(again).Should().Equal("First words");
        program.Saved().Should().Equal(file, "without a change the file itself comes back");
    }

    [Fact]
    public void ACopyWithoutRestrictions_HasTheChanges_AndTheNextSaveIsRestrictedAgain()
    {
        using var program = Conversation.About(Restricted(PdfEncryptionAlgorithm.Aes256));
        program.Change(Note).Error.Should().BeNull(program.Log);

        using var copy = Conversation.About(program.Ask(Unrestricted).Rest);
        Texts(copy).Should().Equal("First words", "Is this the old address?");

        Qpdf(program.Saved(), "owner", "--show-encryption").Should().Contain("Supplied password is owner password");
    }

    /// <summary>What the copy holds besides pages: Rackmac tells people what is lost.</summary>
    [Fact]
    public void ACopyWithoutRestrictions_KeepsAttachmentsScriptsTagsAndForms()
    {
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(1, """
            << /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [8 0 R] >> /MarkInfo << /Marked true >> /StructTreeRoot 9 0 R /Lang (en)
               /Names << /EmbeddedFiles << /Names [(a.txt) 10 0 R] >> /JavaScript << /Names [(s) << /S /JavaScript /JS (var kept = 1;) >>] >> >>
               /Outlines 12 0 R >>
            """);
        pdf.Set(3, RawPdf.Page("/Annots [8 0 R]"));
        pdf.Set(8, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (An answer) /Rect [72 300 200 320] /P 3 0 R /AA << /K << /S /JavaScript /JS (AFNumber();) >> >> >>");
        pdf.Set(9, "<< /Type /StructTreeRoot /K [<< /Type /StructElem /S /P /P 9 0 R /Alt (A tag) >>] >>");
        pdf.Set(10, "<< /Type /Filespec /F (a.txt) /EF << /F 11 0 R >> >>");
        pdf.SetStream(11, "/Type /EmbeddedFile", "Attached words");
        pdf.Set(12, "<< /Type /Outlines /First 13 0 R /Last 13 0 R /Count 1 >>");
        pdf.Set(13, "<< /Title (A heading) /Parent 12 0 R /Dest [3 0 R /Fit] >>");
        using var program = Conversation.About(Encrypted(pdf.Build(), PdfEncryptionAlgorithm.Aes256));

        var copy = program.Ask(Unrestricted).Rest;

        Qpdf(copy, "", "--list-attachments").Should().Contain("a.txt");
        Qpdf(copy, "", "--show-attachment=a.txt").Should().Be("Attached words");
        var all = Qpdf(copy, "", "--qdf", "--object-streams=disable", "--stream-data=uncompress", "-");
        foreach (var kept in new[] { "var kept = 1;", "AFNumber", "An answer", "A tag", "A heading", "/Marked true", "Ordinary page text" })
            all.Should().Contain(kept);
    }

    /// <summary>
    /// Restricted by qpdf and signed by pyHanko 0.38, with RC4 and both kinds of AES. The signature covers what is
    /// encrypted, so what is added has to be encrypted with the same key.
    /// </summary>
    [Theory]
    [InlineData("rc4")]
    [InlineData("aes128")]
    [InlineData("aes256")]
    public void ASignedFile_GetsMarksAtItsEnd_AndStaysSigned(string kind)
    {
        var signed = SignedFile(kind);
        using var program = new Conversation();
        program.Open(signed).Json.TryGetProperty("changes", out _).Should().BeTrue(program.Log);

        program.Change()["signatures"].GetString().Should().Be("kept");
        program.Change(Highlight, Note)["signatures"].GetString().Should().Be("kept", program.Log);

        var saved = program.Ask("""{"ask":"save"}""");
        saved["signatures"].GetString().Should().Be("kept");
        saved.Rest.AsSpan(0, signed.Length).SequenceEqual(signed).Should().BeTrue("a signed byte may not move");
        IsIntact(saved.Rest).Should().BeTrue();
        RawPdf.Text(saved.Rest).Should().NotContain("old address", "it is encrypted like the rest");
        Qpdf(saved.Rest, "owner-1", "--show-encryption", "--check").Should().Contain("Supplied password is owner password");
        Qpdf(saved.Rest, "", "--qdf", "--object-streams=disable", "--decrypt", "-").Should().Contain("(Is this the old address?)");
        using var again = Conversation.About(saved.Rest);
        Texts(again).Should().Equal("First words", "", "Is this the old address?");
        again.Picture().Should().Equal(program.Picture());
    }

    [Fact]
    public void TheCopyOfASignedFile_SaysThatItsSignatureIsBroken_AndTheFileCanStillBeSavedSigned()
    {
        using var program = Conversation.About(SignedFile("aes256"));
        program.Change(Removal).Error.Should().BeNull(program.Log);

        var copy = program.Ask(Unrestricted);

        copy["signatures"].GetString().Should().Be("broken");
        copy["unrestricted"].GetBoolean().Should().BeTrue();
        copy.Json.TryGetProperty("old-content", out _).Should().BeFalse();
        RawPdf.Text(copy.Rest).Should().NotContain("First words");
        Qpdf(copy.Rest, "", "--show-encryption", "--check").Should().Contain("File is not encrypted");

        var saved = program.Ask("""{"ask":"save"}""");
        saved["signatures"].GetString().Should().Be("kept");
        saved["old-content"].GetBoolean().Should().BeTrue();
        IsIntact(saved.Rest).Should().BeTrue();
    }

    [Fact]
    public void AFileWithoutRestrictions_HasNoneToTakeOff()
    {
        using var program = new Conversation();
        program.Open(Plain()).Json.TryGetProperty("unrestrict", out _).Should().BeFalse();

        program.Ask(Unrestricted).Error.Should().Be("unsupported");
        program.Ask("""{"ask":"save","unrestrict":false}""").Error.Should().BeNull();
        program.Ask("""{"ask":"save","unrestrict":"yes"}""").Error.Should().Be("failed");
    }

    private static List<string?> Texts(Conversation program) =>
        [.. program.Marks()["marks"].EnumerateArray().Select(mark => mark.GetProperty("text").GetString())];

    private bool IsIntact(byte[] file)
    {
        File.WriteAllBytes(_path, file);
        return new SignatureVerificationService().VerifySignatures(_path).Should().ContainSingle().Which.ByteRangeIntegrityValid;
    }

    /// <summary>What qpdf, which has its own cryptography, makes of a file.</summary>
    private string Qpdf(byte[] file, string password, params string[] arguments)
    {
        File.WriteAllBytes(_path, file);
        // An output file, here "-", goes after the input.
        var output = arguments.Contains("-");
        try
        {
            using var process = Process.Start(new ProcessStartInfo("qpdf",
                [$"--password={password}", .. arguments.Where(a => a != "-"), _path, .. output ? ["-"] : Array.Empty<string>()])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.Latin1,
            })!;
            var error = process.StandardError.ReadToEndAsync();
            var said = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            process.ExitCode.Should().Be(0, error.Result);
            return said;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            OracleTools.Require(false, "qpdf not installed");
            throw;
        }
    }

    private static byte[] SignedFile(string kind)
    {
        using var stream = typeof(RestrictedFileTests).Assembly
            .GetManifestResourceStream($"Excise.Pages.Tests.Fixtures.SignedRestricted-{kind}.pdf")!;
        using var file = new MemoryStream();
        stream.CopyTo(file);
        return file.ToArray();
    }

    private static byte[] Plain()
    {
        var pdf = new RawPdf { Trailer = "/ID [<0102> <0102>]" };
        pdf.Set(3, RawPdf.Page("/Annots [4 0 R]"));
        pdf.Set(4, "<< /Type /Annot /Subtype /Text /Rect [300 700 318 718] /T (Ann) /Contents (First words) >>");
        return pdf.Build();
    }

    private static byte[] Restricted(PdfEncryptionAlgorithm algorithm) => Encrypted(Plain(), algorithm);

    private static byte[] Encrypted(byte[] file, PdfEncryptionAlgorithm algorithm)
    {
        using var document = PdfDocument.Open(file);
        return document.SaveToBytes(new PdfEncryptionOptions
        {
            Algorithm = algorithm, UserPassword = "", OwnerPassword = "owner", Permissions = NoCopyingOrComments,
        });
    }
}
