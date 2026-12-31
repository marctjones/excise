using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.HiddenContent;
using Excise.Redaction.CopyCheck;
using Excise.TestSupport;
using Xunit;

namespace Excise.Redaction.Tests;

/// <summary>The look through a whole redacted file for words that are still in it, wherever they are.</summary>
public class WholeFileCheckTests
{
    private const string Term = "Quillfeather";

    private static IReadOnlyList<WholeFileFinding> Look(RawPdf pdf, string term = Term, bool isSavedFile = true, RedactionOptions? options = null)
    {
        using var document = PdfDocument.Open(pdf.Build());
        return WholeFileCheck.Find(document, [(options ?? RedactionOptions.Default).QueryFor(term)], isKept: null, isSavedFile).Found;
    }

    private static RawPdf WithCatalog(string entries, params string[] objects)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R {entries} >>");
        for (var i = 0; i < objects.Length; i++) pdf.Set(10 + i, objects[i]);
        return pdf;
    }

    private static string Utf16Hex(string text) => "<" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(text)) + ">";

    public static TheoryData<string, string, string[]> Places() => new()
    {
        { "Other", $"/Acme_Client ({Term})", [] },
        { "Other", $"/Acme_{Term} true", [] },
        { "Other", $"/Acme << /Deep [ [ << /Who /{Term} >> ] ] >>", [] },
        { "Other", "/Acme 10 0 R", [$"(for {Term})"] },
        { "Other", "/Acme 10 0 R", [RawPdf.Stream($"client={Term}\n")] },
        { "Other", $"/Acme (Quill\\\nfeather)", [] },
        { "Other", $"/Acme {Utf16Hex(Term)}", [] },
        { "ProgramData", "/PieceInfo << /Acme << /Private 10 0 R >> >>", [RawPdf.Stream(new string('\0', 200) + Term + new string('\u0001', 200))] },
        { "Metadata", "/Metadata 10 0 R", [RawPdf.Stream($"<x xmlns:p='urn:p'><p:Client>Quill&#102;eather</p:Client></x>")] },
        { "Metadata", "/Metadata 10 0 R", [RawPdf.Stream($"<x xmlns:p='http://ns.adobe.com/pdfx/1.3/'><p:{Term}>1</p:{Term}></x>")] },
        { "XfaForm", "/AcroForm << /Fields [] /XFA 10 0 R >>", [RawPdf.Stream("<a><b>Quill<i>feather</i></b></a>")] },
        { "Bookmark", "/Outlines << /First 10 0 R /Last 10 0 R /Count 1 >>", [$"<< /Title (Letter) /Acme ({Term}) >>"] },
        { "FormField", "/AcroForm << /Fields [10 0 R] >>", [$"<< /FT /Tx /T (a) /TU ({Term}) >>"] },
        { "Layer", "/OCProperties << /OCGs [10 0 R] >>", [$"<< /Type /OCG /Name (Plan) /Acme ({Term}) >>"] },
        { "Other", "/URI << /Base (http://a.example/Quill%66eather/) >>", [] },
        { "Metadata", "/Metadata 10 0 R", [RawPdf.Stream("<x><a>http://a.example/?q=Quill%66eather</a></x>")] },
        { "Tag", "/StructTreeRoot 10 0 R", ["<< /K 11 0 R >>", $"<< /Type /StructElem /S /P /ID ({Term}) >>"] },
        { "Tag", "/StructTreeRoot 10 0 R", [$"<< /Namespaces [<< /Type /Namespace /NS (http://{Term}.example/tags) >>] >>"] },
        { "Tag", "/StructTreeRoot 10 0 R", [$"<< /Namespaces [<< /Type /Namespace /NS (http://a.example) /RoleMapNS << /{Term} /P >> >>] >>"] },
        { "Tag", "/StructTreeRoot 10 0 R", ["<< /K 11 0 R >>", $"<< /Type /StructElem /S /TD /A << /O /Table /Headers [({Term})] >> >>"] },
        { "Tag", "/StructTreeRoot 10 0 R", ["<< /K 11 0 R >>", $"<< /Type /StructElem /S /TD /A << /O /Table /Summary ({Term}) >> >>"] },
        { "Tag", "/StructTreeRoot 10 0 R", ["<< /K 11 0 R >>", $"<< /Type /StructElem /S /TD /A << /O /UserProperties /P [<< /N (Client) /V ({Term}) >>] >> >>"] },
        { "Script", "/Names << /JavaScript << /Names [(a) 10 0 R] >> >>", [$"<< /S /JavaScript /JS (var a = '{Term}';) >>"] },
    };

    [Theory]
    [MemberData(nameof(Places))]
    public void AWordAnywhere_IsFound_AndItsPlaceNamed(string place, string catalog, string[] objects)
    {
        var found = Look(WithCatalog(catalog, objects));

        found.Should().ContainSingle().Which.Place.ToString().Should().Be(place);
    }

    [Fact]
    public void ANamespaceOfPdfItself_IsNoFinding()
    {
        Look(WithCatalog("/StructTreeRoot 10 0 R", "<< /Namespaces [<< /Type /Namespace /NS (http://www.w3.org/1998/Math/MathML) >>] >>"), "Math")
            .Should().BeEmpty();
    }

    [Fact]
    public void AnAddressWithPlusForSpaces_IsRead()
    {
        Look(WithCatalog("/URI << /Base (http://a.example/?q=Ann+Quill%66eather) >>"), "Ann Quillfeather").Should().ContainSingle();
    }

    [Fact]
    public void ACommentWithoutAType_IsNamed_WithItsPage()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [10 0 R]"));
        pdf.Set(10, $"<< /Subtype /Text /Rect [0 0 9 9] /Contents (note) /Acme ({Term}) >>");

        Look(pdf).Should().Equal(new WholeFileFinding(WholeFilePlace.Comment, 1, 10, "Acme"));
    }

    [Fact]
    public void ThePictureOfACamera_NamesTheWord()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page(resources: "/XObject << /P 10 0 R >>"));
        pdf.SetStream(10, "/Type /XObject /Subtype /Image /Width 1 /Height 1 /Filter /DCTDecode", $"\u00ff\u00d8\u00ff\u00fe\0\u0010{Term}\u00ff\u00d9");

        Look(pdf).Should().ContainSingle().Which.Place.Should().Be(WholeFilePlace.Picture);
    }

    /// <summary>A save leaves them out, so only a file that was read again is searched for them.</summary>
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void AnObjectNothingRefersTo_CountsInASavedFile(bool isSavedFile, int expected)
    {
        var pdf = new RawPdf();
        pdf.Set(10, $"({Term})");

        Look(pdf, isSavedFile: isSavedFile).Should().HaveCount(expected);
    }

    [Theory]
    // PDF's own words
    [InlineData("Contents", "/Acme /Contents")]
    [InlineData("Highlight", "/Acme << /Subtype /Highlight >>")]
    [InlineData("High", "/Acme << /Subtype /Highlight >>")]
    // fonts, colours, dates and identifiers
    [InlineData("Garamond", "/Acme << /Type /Font /BaseFont /ABCDEF+Garamond /FontFamily (Garamond) >>")]
    [InlineData("Garamond", "/Acme << /Font << /Garamond 6 0 R >> >>")]
    [InlineData("Coated", "/OutputIntents [<< /Type /OutputIntent /Info (Coated paper) >>]")]
    [InlineData("2026", "/Acme (D:20261229101112+01'00')")]
    [InlineData("Adobe", "/Acme << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >>")]
    [InlineData("abc", "/Acme [/Indexed /DeviceGray 3 (abcd)]")]
    public void WhatSaysNothingAboutTheDocument_IsNotReported(string term, string catalog) =>
        Look(WithCatalog(catalog), term).Should().BeEmpty();

    [Fact]
    public void AnXmlPackage_IsReadWithoutItsOwnMarkup() =>
        Look(WithCatalog("/Metadata 10 0 R",
            RawPdf.Stream("<Creator xmlns='http://purl.org/dc/elements/1.1/' xmlns:q='urn:Creator'><q:name>Ann</q:name></Creator>")), "Creator")
            .Should().BeEmpty();

    [Fact]
    public void WholeWordRules_Hold()
    {
        var pdf = WithCatalog("/Acme (sleeve)");
        Look(pdf, "lee", options: RedactionOptions.Default with { WholeWord = true }).Should().BeEmpty();
        Look(pdf, "lee", options: RedactionOptions.Default with { WholeWord = false }).Should().ContainSingle();
    }

    [Fact]
    public void ThePolicy_WarnsWithoutRepeatingTheWord()
    {
        using var document = PdfDocument.Open(WithCatalog($"/Acme_Client ({Term})").Build());

        var report = RedactedCopySafetyPolicy.Evaluate(
            document, RedactedCopySafetyRequest.ForTerms([Term], RedactionOptions.Default));

        var warning = report.Warnings.Should().ContainSingle(w => w.Contains("whole file", StringComparison.Ordinal)).Which;
        warning.Should().Contain("in 1 place: another part of the file (object 1)").And.NotContain(Term);
    }

    [Fact]
    public void ManyPlaces_AreCounted_NotAllNamed()
    {
        var findings = Enumerable.Range(1, 11).Select(n => new WholeFileFinding(WholeFilePlace.Comment, n, n, "Contents")).ToList();

        RedactedCopyWholeFileCheck.Describe(new WholeFileResult(findings, [])).Should().ContainSingle().Which
            .Should().Contain("in 11 places").And.Contain("a comment or link on page 8 (object 8, /Contents); and 3 more.")
            .And.NotContain("page 9");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("open sesame")]
    public void ASavedFile_IsReadFromTheDisk_AlsoWithAPassword(string? password)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-whole-file-{Guid.NewGuid():N}.pdf");
        try
        {
            using (var document = PdfDocument.Open(WithCatalog($"/Acme_Client ({Term})").Build()))
                document.Save(path, password == null ? null : new Excise.Objects.Encryption.PdfEncryptionOptions { UserPassword = password });
            var request = RedactedCopySafetyRequest.ForTerms([Term], RedactionOptions.Default);

            RedactedCopyWholeFileCheck.OfSavedFile(path, password, request).Should().ContainSingle().Which.Should().Contain("in 1 place");
            if (password != null)
                RedactedCopyWholeFileCheck.OfSavedFile(path, "wrong", request).Should().Equal(Excise.Redaction.Localization.RedactionMessages.WholeFileCheckFailed);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ACommentTheUserKept_IsNotReported()
    {
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("/Annots [10 0 R 11 0 R]"));
        pdf.Set(10, $"<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents ({Term}) >>");
        pdf.Set(11, $"<< /Type /Annot /Subtype /Text /Rect [0 0 9 9] /Contents ({Term}) >>");
        using var document = PdfDocument.Open(pdf.Build());

        WholeFileCheck.Find(document, [RedactionOptions.Default.QueryFor(Term)], new KeptCarriers([10]).Holds, isSavedFile: true).Found
            .Should().ContainSingle().Which.ObjectNumber.Should().Be(11);
    }
}
