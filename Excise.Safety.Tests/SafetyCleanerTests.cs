using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.Xfa;
using Xunit;

namespace Excise.Safety.Tests;

/// <summary>What a cleaned copy loses and keeps. The saved bytes are read as text too, not only with Excise's own scan.</summary>
public class SafetyCleanerTests
{
    private static SafetyCleanedCopy Clean(byte[] pdf, string? password = null, PdfEncryptionOptions? encryption = null) =>
        SafetyCleaner.Clean(new MemoryStream(pdf), password, encryption, cancellationToken: TestContext.Current.CancellationToken);

    private static string Text(SafetyCleanedCopy copy)
    {
        using var document = PdfDocument.Open(copy.Bytes);
        return document.GetPage(1).Text;
    }

    /// <summary>The bytes of the copy, and what its compressed parts hold, unpacked without Excise.</summary>
    private static string Raw(SafetyCleanedCopy copy)
    {
        var bytes = Encoding.Latin1.GetString(copy.Bytes);
        var all = new StringBuilder(bytes);
        for (var at = bytes.IndexOf("stream\n", StringComparison.Ordinal); at >= 0; at = bytes.IndexOf("stream\n", at + 1, StringComparison.Ordinal))
        {
            try
            {
                using var zlib = new ZLibStream(new MemoryStream(copy.Bytes, at + 7, copy.Bytes.Length - at - 7), CompressionMode.Decompress);
                using var unpacked = new MemoryStream();
                zlib.CopyTo(unpacked);
                all.Append('\n').Append(Encoding.Latin1.GetString(unpacked.ToArray()));
            }
            catch (InvalidDataException)
            {
                // Not compressed, and so in the bytes already.
            }
        }
        return all.ToString();
    }

    private static byte[] Pdf(string catalog = "", string page = "", params (int Number, string Body)[] objects)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R {catalog} >>");
        pdf.Set(3, RawPdf.Page(page, "/Font << /F1 4 0 R >>"));
        foreach (var (number, body) in objects)
            pdf.Set(number, body);
        return pdf.Build();
    }

    [Fact]
    public void ActionsThatRunByThemselves_AreGone_AndThePageStays()
    {
        foreach (var action in UnsafeFeatureFixtures.Actions.Where(a => a.Name is not ("hide-field" or "named-print" or "reset-form")))
        {
            var copy = Clean(UnsafeFeatureFixtures.ByItself(action));

            copy.Left.Should().BeEmpty(action.Name);
            copy.Removed.Should().NotBeEmpty(action.Name);
            Text(copy).Should().Contain(UnsafeFeatureFixtures.PageText, action.Name);
            Raw(copy).Should()
                .NotMatchRegex(@"example\.invalid/\w", action.Name).And.NotContain(UnsafeFeatureFixtures.MissingProgram, action.Name)
                .And.NotContain(UnsafeFeatureFixtures.MissingFile, action.Name).And.NotContain("/JavaScript", action.Name);
        }
    }

    [Fact]
    public void ALinkThatStartsAProgram_DoesNothing_AndAWebLinkStays()
    {
        var copy = Clean(Pdf(page: "/Annots [10 0 R 11 0 R]", objects:
        [
            (10, "<< /Type /Annot /Subtype /Link /Rect [0 0 9 9] /A << /S /Launch /F (setup.exe) /Next << /S /Launch /F (second.exe) >> >> >>"),
            (11, "<< /Type /Annot /Subtype /Link /Rect [9 9 20 20] /A << /S /URI /URI (https://example.com/kept) >> >>"),
        ]));

        var bytes = Raw(copy);
        bytes.Should().NotContain("setup.exe").And.NotContain("second.exe").And.Contain("https://example.com/kept");
        copy.Left.Should().BeEmpty();
    }

    [Fact]
    public void OneSuspiciousThing_TakesEveryScriptWithIt()
    {
        var copy = Clean(Pdf("/OpenAction 10 0 R /AcroForm << /Fields [11 0 R] >>", "/Annots [11 0 R]",
            (10, "<< /S /Launch /F (setup.exe) >>"),
            (11, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Total) /V (42) /Rect [0 0 99 20] /AA << /C << /S /JavaScript /JS (hiddenTrick\\(\\)) >> >> >>")));

        copy.ScriptsRemoved.Should().Be(1);
        Raw(copy).Should().NotContain("hiddenTrick").And.Contain("(42)", "what was filled in stays");
    }

    [Fact]
    public void ADamagedFile_KeepsItsScripts()
    {
        var pdf = Pdf("/AcroForm << /Fields [11 0 R] >>", "/Annots [11 0 R]",
            (11, "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Total) /Rect [0 0 99 20] /AA << /C << /S /JavaScript /JS (calculate\\(\\)) >> >> >>"));

        var copy = Clean([.. pdf, .. "\n90 0 obj\n<< /Unused true >>\nendobj\n"u8]);

        copy.Before.Result.Should().Be(SafetyResult.Damaged);
        copy.Left.Should().BeEmpty();
        copy.ScriptsRemoved.Should().Be(0);
        Raw(copy).Should().Contain("calculate");
    }

    [Fact]
    public void AnAttachedProgram_TakesAllAttachmentsWithIt()
    {
        var copy = Clean(Pdf("/Names << /EmbeddedFiles << /Names [(a) 10 0 R (b) 11 0 R] >> >>", "",
            (10, "<< /Type /Filespec /F (setup.exe) /EF << /F 12 0 R >> >>"),
            (11, "<< /Type /Filespec /F (letter.doc) /EF << /F 13 0 R >> >>"),
            (12, RawPdf.Stream("the program", "/Type /EmbeddedFile")), (13, RawPdf.Stream("the letter", "/Type /EmbeddedFile"))));

        copy.AttachmentsRemoved.Should().Be(2);
        copy.Left.Should().BeEmpty();
        Raw(copy).Should().NotContain("the program").And.NotContain("the letter");
    }

    [Fact]
    public void AnOrdinaryAttachment_StaysWhenSomethingElseIsSuspicious()
    {
        var copy = Clean(Pdf("/OpenAction << /S /Launch /F (setup.exe) >> /Names << /EmbeddedFiles << /Names [(b) 11 0 R] >> >>", "",
            (11, "<< /Type /Filespec /F (letter.doc) /EF << /F 13 0 R >> >>"), (13, RawPdf.Stream("the letter", "/Type /EmbeddedFile"))));

        copy.AttachmentsRemoved.Should().Be(0);
        Raw(copy).Should().Contain("the letter").And.NotContain("setup.exe");
    }

    [Fact]
    public void ContentFromAnotherFile_IsNoLongerAskedFor()
    {
        foreach (var name in new[] { "content-in-other-file", "image-on-the-web", "page-from-other-file" })
        {
            var copy = Clean(UnsafeFeatureFixtures.All().Single(f => f.Name == name).Bytes);

            copy.Left.Should().BeEmpty(name);
            Raw(copy).Should().NotMatchRegex(@"example\.invalid/\w", name);
            Text(copy).Should().Contain(UnsafeFeatureFixtures.PageText, name);
        }
    }

    [Fact]
    public void EveryFileThatHangsReaders_GivesACopyWithNothingLeft()
    {
        foreach (var (name, textIsReadable, build) in HangingFileFixtures.All.Where(f => !f.Name.StartsWith("large-streams", StringComparison.Ordinal)))
        {
            var copy = Clean(build());

            copy.Left.Should().BeEmpty(name);
            if (textIsReadable)
                Text(copy).Should().Contain(HangingFileFixtures.PageText, name);
        }
    }

    [Fact]
    public void DrawingsThatRepeatEachOther_AreCutWhereTheyBecomeTooMany()
    {
        var levels = Enumerable.Range(0, 7).Select(i => (10 + i, RawPdf.Stream(
            string.Concat(Enumerable.Repeat("/X Do ", 10)),
            $"/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X {11 + i} 0 R >> >>"))).ToList();
        var pdf = new RawPdf();
        pdf.Set(3, RawPdf.Page("", "/Font << /F1 4 0 R >> /XObject << /X 10 0 R >>", "[5 0 R 30 0 R]"));
        pdf.SetStream(30, "", "/X Do");
        foreach (var (number, body) in levels)
            pdf.Set(number, body);
        pdf.Set(17, RawPdf.Stream("/X Do", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X 18 0 R >> >>"));
        pdf.Set(18, RawPdf.Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"));

        var copy = Clean(pdf.Build());

        copy.Before.Findings.Should().Contain(f => f.Kind == SafetyFindingKind.RepeatedDrawing);
        copy.Left.Should().BeEmpty();
        Text(copy).Should().Contain("Ordinary page text");
    }

    [Fact]
    public void DamagedCompressedData_KeepsItsReadableStart()
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.NoCompression, leaveOpen: true))
        {
            zlib.Write(Encoding.ASCII.GetBytes("BT /F1 12 Tf 72 600 Td (Readable start) Tj ET\n" + new string(' ', 70_000)));
            zlib.Flush();
        }
        // The second block's header is no longer valid.
        var data = packed.ToArray();
        Array.Fill(data, (byte)0xFF, data.Length - 5000, 5000);
        data[2 + 5 + 65535] = 0xFF;
        var pdf = new RawPdf();
        pdf.SetStream(5, "/Filter /FlateDecode", data);

        var copy = Clean(pdf.Build());

        copy.Before.Findings.Should().Contain(f => f.Kind == SafetyFindingKind.DamagedData);
        copy.Left.Should().BeEmpty();
        Text(copy).Should().Contain("Readable start");
    }

    [Fact]
    public void WhatStandsAroundThePdf_IsLeftOut()
    {
        var copy = Clean([.. "MZ program "u8, .. Pdf(), .. "PK\u0003\u0004 archive"u8]);

        copy.Left.Should().BeEmpty();
        Raw(copy).Should().StartWith("%PDF-").And.NotContain(" archive").And.NotContain("MZ program");
    }

    [Fact]
    public void ADynamicForm_LosesItsScriptsAndOutsideFiles_AndStaysReadable()
    {
        var source = UnsafeFeatureFixtures.XfaJavaScript();
        byte[] hostile;
        using (var document = PdfDocument.Open(source))
        {
            var form = document.Catalog.ResolveDictionary(document, "AcroForm")!;
            var stream = document.Resolve(form.GetOptional("XFA")!) is Excise.Objects.Primitives.PdfArray parts
                ? parts.Select(document.Resolve).OfType<Excise.Objects.Primitives.PdfStream>().First()
                : (Excise.Objects.Primitives.PdfStream)document.Resolve(form.GetOptional("XFA")!);
            stream.DecodedData = [.. "<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>"u8, .. stream.DecodedData];
            hostile = document.SaveToBytes();
        }

        var copy = Clean(hostile);

        copy.Before.Findings.Should().Contain(f => f.Kind == SafetyFindingKind.FormReadsOutsideFile);
        copy.Left.Should().BeEmpty();
        copy.ScriptsRemoved.Should().BeGreaterThan(0);
        using var saved = PdfDocument.Open(copy.Bytes);
        saved.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        saved.GetPage(1).Text.Should().Contain(UnsafeFeatureFixtures.PageText);
    }

    [Fact]
    public void NamesOfOutsideFiles_GoWithTheirDeclaration() =>
        OutsideReferences.Remove("<!DOCTYPE a [<!ENTITY x SYSTEM \"f\">]><a>&x;1 &amp; 2 &#65;</a>").Should().Be("<a>1 &amp; 2 &#65;</a>");

    [Fact]
    public void AProtectedFile_GivesAProtectedCopy()
    {
        byte[] locked;
        using (var document = PdfDocument.Open(Pdf("/OpenAction << /S /Launch /F (setup.exe) >>")))
            locked = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "open", OwnerPassword = "own" });

        var copy = Clean(locked, "open");

        var withoutPassword = () => PdfDocument.Open(copy.Bytes);
        withoutPassword.Should().Throw<PdfPasswordException>();
        SafetyScanner.Scan(new MemoryStream(copy.Bytes), "open", SafetyScanDepth.WholeFile, TestContext.Current.CancellationToken)
            .Result.Should().Be(SafetyResult.NothingFound);
    }

    [Fact]
    public void ASignedFile_LosesItsSignature_AndSaysSo()
    {
        var copy = Clean([.. CarrierTrapFixtures.Signed(null, "Ann Example", "Ann Example"), .. "PK\u0003\u0004"u8]);

        copy.SignaturesRemoved.Should().Be(1);
        copy.Left.Should().BeEmpty();
    }

    [Fact]
    public void AFileWithoutAReadablePage_GivesNoCopy()
    {
        var pdf = new RawPdf();
        pdf.Set(2, "<< /Type /Pages /Kids [2 0 R] /Count 1 >>");
        pdf.Set(3, "null");

        var clean = () => Clean(pdf.Build());

        clean.Should().Throw<PdfParseException>().WithMessage("None of its pages can be read*");
    }

    [Theory]
    [InlineData("[3 0 R 2 0 R]", 2)]
    [InlineData("[3 0 R 6 0 R]", 2)]
    [InlineData("[3 0 R 99 0 R]", 2)]
    [InlineData("[3 0 R]", 2)]
    public void APageListThatContainsItselfOrCountsTooMany_IsWrittenAnew(string kids, int count)
    {
        var pdf = new RawPdf();
        pdf.Set(2, $"<< /Type /Pages /Kids {kids} /Count {count} /MediaBox [0 0 300 400] >>");
        pdf.Set(6, "<< /Type /Pages /Kids [7 0 R] /Count 1 >>");
        pdf.Set(7, "<< /Type /Pages /Kids [6 0 R] /Count 1 >>");

        var copy = Clean(pdf.Build());

        copy.Left.Should().BeEmpty();
        copy.Removed.Should().NotBeEmpty();
        using var saved = PdfDocument.Open(copy.Bytes);
        saved.PageCount.Should().Be(1);
        saved.GetPage(1).Text.Should().Contain("Ordinary page text");
        ((Excise.Objects.Primitives.PdfDictionary)saved.Resolve(saved.Catalog.GetOptional("Pages")!)).ResolveArray(saved, "Kids")!.Count.Should().Be(1);
    }

    [Fact]
    public void AnAttachmentThatAScriptOpens_GoesWithIt()
    {
        var copy = Clean(Pdf("/OpenAction << /S /JavaScript /JS (this.exportDataObject\\({cName:'a',nLaunch:2}\\)) >> /Names << /EmbeddedFiles << /Names [(a) 11 0 R] >> >>", "",
            (11, "<< /Type /Filespec /F (Verified. However Jpeg, Docx, .xlsx) /EF << /F 13 0 R >> >>"), (13, RawPdf.Stream("the letter", "/Type /EmbeddedFile"))));

        copy.AttachmentsRemoved.Should().Be(1);
        Raw(copy).Should().NotContain("the letter").And.NotContain("exportDataObject");
    }

    [Fact]
    public void AScriptWhereNothingRunsIt_GoesToo()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /Names << /JavaScript << /Names [(a) 10 0 R] >> >> >>");
        pdf.Set(3, RawPdf.Page("/AA << /O << /S /Launch /F (setup.exe) >> /C << /S /Rendition /OP 0 /JS (second\\(\\)) >> >>", "/Font << /F1 4 0 R >>", "10 0 R"));
        pdf.Set(10, "<< /S /JavaScript /JS (hiddenTrick\\(\\)) >>");

        var copy = Clean(pdf.Build());

        Raw(copy).Should().NotContain("hiddenTrick").And.NotContain("second").And.NotContain("setup.exe");
    }

    [Fact]
    public void AnAttachmentThatIsSavedAndThenStarted_Goes()
    {
        var copy = Clean(Pdf("/OpenAction << /S /JavaScript /JS (this.exportDataObject\\({cName:'a',nLaunch:0}\\)) >> /Names << /EmbeddedFiles << /Names [(a) 11 0 R] >> >>",
            "/AA << /O << /S /Launch /F (setup.exe) >> >>",
            (11, "<< /Type /Filespec /F (form.pdf) /EF << /F 13 0 R >> >>"), (13, RawPdf.Stream("the letter", "/Type /EmbeddedFile"))));

        copy.AttachmentsRemoved.Should().Be(1);
        Raw(copy).Should().NotContain("the letter");
    }
}
