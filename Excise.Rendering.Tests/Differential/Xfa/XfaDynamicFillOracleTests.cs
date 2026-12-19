using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Primitives;
using Excise.Core.Encryption;
using Excise.Core.Text.Segmentation;
using Excise.Core.Xfa;
using Excise.Rendering.Differential;
using Excise.TestSupport;
using SkiaSharp;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Xfa;

/// <summary>
/// #2029 (XFA Phase 3 S2): the plan's section 3 leak tests for filling a dynamic XFA form, read by tools
/// that are not excise: the inflating byte scanner, qpdf's decoded dump of every object, mutool text and
/// mutool pixels. Change A to B leaves no trace of A, clearing leaves nothing, and a redaction after a
/// fill removes the value from every carrier (decisions 5 and 17), hidden and <c>dataRef</c> copies
/// included. Each oracle has a planted failure that turns it red. The pdf.js check is a manual run, not
/// a test here: fill with <c>excise fill-form</c>, empty <c>/AcroForm /Fields</c> in a test copy with
/// mutool (pdf.js ignores the XFA while AcroForm fields exist; owner decision on #2036, never shipped),
/// then read each control's box and value with <c>scripts/xfa-pdfjs-field-boxes.mjs</c>.
/// </summary>
[Trait("Kind", "Oracle")]
public class XfaDynamicFillOracleTests : IDisposable
{
    private const int Dpi = 72;
    private const string Secret = "Quillfeather";

    private readonly List<string> _temp = new();

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    /// <summary>FullName shows the value; Shadow, hidden, binds the same data node; City is the control.</summary>
    private static byte[] HiddenCopyForm() => XfaTestForms.BuildPdf(
        XfaTestForms.Template(
            "<field name=\"FullName\" x=\"1in\" y=\"1in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui>"
            + "<caption reserve=\"1in\"><value><text>Name</text></value></caption></field>"
            + "<field name=\"Shadow\" presence=\"hidden\" x=\"1in\" y=\"3in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui>"
            + "<bind match=\"dataRef\" ref=\"$record.FullName\"/></field>"
            + "<field name=\"City\" x=\"1in\" y=\"5in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui></field>",
            layout: "position"),
        XfaTestForms.Data("<City>Springfield</City>"));

    private const string FullName = "form1[0].FullName[0]";

    // FullName's box: x 1in..5in, y 1in..1.4in from the top of the content area (inset 0.25in).
    private static readonly PdfRectangle FullNameBox = new(90, 792 - 120, 380, 792 - 88);

    // The value part of the box (after the 1in caption), where only the value draws ink.
    private static readonly PdfRectangle ValueBox = new(FullNameBox.Left + 75, FullNameBox.Bottom + 2, FullNameBox.Right - 2, FullNameBox.Top - 2);

    private static void RequireTools()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
    }

    private string Save(PdfDocument document, string tag, PdfEncryptionOptions? encryption = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-xfa-s2-{tag}-{Guid.NewGuid():N}.pdf");
        _temp.Add(path);
        document.Save(path, encryption);
        return path;
    }

    private static PdfDocument LaidOut(byte[] bytes)
    {
        var document = PdfDocument.Open(bytes);
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return document;
    }

    private static void Set(PdfDocument document, string name, string? value) => document.GetAcroForm()!.FindField(name)!.SetValue(value);

    private static bool Dark(SKColor c) => c.Red < 160 || c.Green < 160 || c.Blue < 160;

    private static double InkFractionIn(SKBitmap bmp, PdfRectangle box)
    {
        int x0 = Math.Max(0, (int)Math.Floor(box.Left)), x1 = Math.Min(bmp.Width - 1, (int)Math.Ceiling(box.Right));
        int y0 = Math.Max(0, (int)Math.Floor(bmp.Height - box.Top)), y1 = Math.Min(bmp.Height - 1, (int)Math.Ceiling(bmp.Height - box.Bottom));
        int ink = 0, total = 0;
        for (var y = y0; y <= y1; y++)
            for (var x = x0; x <= x1; x++)
            {
                total++;
                if (Dark(bmp.GetPixel(x, y))) ink++;
            }
        return total == 0 ? 0 : (double)ink / total;
    }

    private static double ValueInk(string path)
    {
        using var raster = MutoolReferenceRenderer.RenderPage(path, 1, Dpi);
        raster.Should().NotBeNull();
        return InkFractionIn(raster!, ValueBox);
    }

    /// <summary>Every oracle: scanner, qpdf's decoded dump, mutool's text.</summary>
    private static void AssertNoTrace(string path, string term)
    {
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), term).Should().BeEmpty("no carrier keeps the value");
        var dump = QpdfReferenceTool.DecodedObjectDump(path);
        dump.Should().NotBeNull();
        Encoding.Latin1.GetString(dump!).Should().NotContain(term, "qpdf's dump of every object holds no copy of the value");
        MutoolTextExtractor.ExtractPage(path, 1).Should().NotContain(term);
    }

    // ================================================================ change A to B

    [Fact]
    public void ChangeAToB_LeavesNoTraceOfA_AndMutoolReadsB()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");
        document.GetAcroForm()!.FindField("form1[0].Shadow[0]")!.Value.Should().Be($"Jane {Secret}",
            "fixture sanity: the dataRef copy took the value, so a stale copy of it would be a leak");

        Set(document, FullName, "Jane Beta");
        var path = Save(document, "change");

        AssertNoTrace(path, Secret);
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("Jane Beta");
        QpdfReferenceTool.AcroFormFieldValues(path)!.Should().Contain(new KeyValuePair<string, string?>(FullName, "Jane Beta"));
    }

    [Fact]
    public void Planted_OldPageObjectsKeptReachable_TheScannerAndQpdfSeeA()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");
        var oldField = document.GetAcroForm()!.FindField(FullName)!.RawDictionary;
        var oldContents = document.Pages[0].Dictionary.GetOptional("Contents")!;

        Set(document, FullName, "Jane Beta");
        // The defect the check exists for: the replaced field, widget and appearance kept reachable.
        var keep = new PdfArray();
        keep.Add(oldField);
        keep.Add(oldContents);
        document.Catalog["Planted"] = keep;
        var path = Save(document, "change-plant");

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), Secret).Should().NotBeEmpty();
        Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!).Should().Contain(Secret);
    }

    // ================================================================ clear

    [Fact]
    public void Clearing_LeavesNothing_InkGone()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");
        Set(document, FullName, null);
        var path = Save(document, "clear");

        AssertNoTrace(path, Secret);
        ValueInk(path).Should().BeLessThan(0.001, "an empty field draws no value");
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("Springfield", "the other field still shows");
    }

    [Fact]
    public void Planted_NotCleared_EveryOracleSeesTheValue()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");
        var path = Save(document, "clear-plant");

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), Secret).Should().NotBeEmpty();
        Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!).Should().Contain(Secret);
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain(Secret, "mutool reads the filled value from the widget");
        ValueInk(path).Should().BeGreaterThan(0.01, "the ink check sees a drawn value");
    }

    // ================================================================ redact after fill

    [Fact]
    public void AreaRedaction_AfterAFill_LeavesNoCopy_HiddenDataRefCopyIncluded()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");

        document.Pages[0].RedactArea(FullNameBox, RedactionOptions.Default with { DrawBox = false });
        var path = Save(document, "redact-area");

        AssertNoTrace(path, Secret);
        ValueInk(path).Should().BeLessThan(0.001);
        QpdfReferenceTool.XfaPacketObjects(path).Should().BeNull("decision 5: no /XFA after a redaction");
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("Springfield");
    }

    [Fact]
    public void TermRedaction_AfterAFill_LeavesNoCopy()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");

        var report = document.RedactText(Secret, RedactionOptions.Default);
        var path = Save(document, "redact-term");

        report.VerifiedRemovals.Should().BeGreaterThan(0);
        AssertNoTrace(path, Secret);
        QpdfReferenceTool.XfaPacketObjects(path).Should().BeNull();
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("Jane");
    }

    [Fact]
    public void Planted_XfaPacketsPutBackAfterTheRedaction_TheScannerAndQpdfSeeTheValue()
    {
        RequireTools();
        using var document = LaidOut(HiddenCopyForm());
        Set(document, FullName, $"Jane {Secret}");
        var acroForm = (PdfDictionary)document.Resolve(document.Catalog.GetOptional("AcroForm")!);
        var packets = acroForm.GetOptional("XFA")!;
        // RemoveXfaForm frees the packet objects, so the plant keeps the resolved streams themselves.
        var kept = ((PdfArray)document.Resolve(packets)).Select(item => document.Resolve(item)).ToList();

        document.Pages[0].RedactArea(FullNameBox, RedactionOptions.Default with { DrawBox = false });
        // The defect decision 5 exists for: the filled datasets survive the redaction.
        var restored = new PdfArray();
        foreach (var item in kept)
            restored.Add(item is PdfStream ? document.AddIndirectObject(item) : item);
        ((PdfDictionary)document.Resolve(document.Catalog.GetOptional("AcroForm")!))["XFA"] = restored;
        var path = Save(document, "redact-plant");

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), Secret).Should().NotBeEmpty();
        Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!).Should().Contain(Secret);
    }

    // ================================================================ IMM 5257e: encrypted real form

    private static byte[] Imm()
    {
        var source = TestRepoLayout.FindFile("test-pdfs", "xfa-real", "imm5257e.pdf");
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason(
            "xfa-real corpus (scripts/download-xfa-real-corpus.sh)", "test-pdfs/xfa-real/imm5257e.pdf"));
        return File.ReadAllBytes(source!);
    }

    private const string ImmFamilyName = "form1[0].Page1[0].PersonalDetails[0].Name[0].FamilyName[0]";

    [Fact]
    public void Imm5257e_FillChangeAndSave_KeepsTheEncryption_AndLeavesNoTraceOfA()
    {
        RequireTools();
        var bytes = Imm();
        var source = Path.Combine(Path.GetTempPath(), $"excise-xfa-s2-imm-source-{Guid.NewGuid():N}.pdf");
        _temp.Add(source);
        File.WriteAllBytes(source, bytes);
        using var document = LaidOut(bytes);

        Set(document, ImmFamilyName, Secret);
        Set(document, ImmFamilyName, "Betaname");
        var path = Save(document, "imm", document.GetReEncryptionOptions(string.Empty));

        var before = QpdfReferenceTool.ShowEncryption(source, string.Empty)!;
        var after = QpdfReferenceTool.ShowEncryption(path, string.Empty)!;
        string Line(string text, string key) => text.Split('\n').Single(l => l.StartsWith(key, StringComparison.Ordinal)).Trim();
        foreach (var key in new[] { "R = ", "P = ", "stream encryption method", "string encryption method" })
            Line(after, key).Should().Be(Line(before, key), $"/Encrypt {key.Trim()} unchanged");
        QpdfReferenceTool.Check(path, string.Empty)!.Value.Success.Should().BeTrue();

        var decrypted = Path.Combine(Path.GetTempPath(), $"excise-xfa-s2-imm-plain-{Guid.NewGuid():N}.pdf");
        _temp.Add(decrypted);
        QpdfReferenceTool.Decrypt(path, decrypted, string.Empty).Should().BeTrue("qpdf decrypts with the empty user password");
        AssertNoTrace(decrypted, Secret);
        var datasets = Encoding.UTF8.GetString(QpdfReferenceTool.DecodedObjectDump(decrypted)!);
        datasets.Should().Contain("<FamilyName>Betaname</FamilyName>", "the datasets hold the new value");
        MutoolTextExtractor.ExtractPage(path, 1, string.Empty).Should().Contain("Betaname");
    }

    [Fact]
    public void Imm5257e_TermRedactionAfterAFill_LeavesNoCopy()
    {
        RequireTools();
        using var document = LaidOut(Imm());
        Set(document, ImmFamilyName, Secret);

        var report = document.RedactText(Secret, RedactionOptions.Default);
        var path = Save(document, "imm-redact", document.GetReEncryptionOptions(string.Empty));

        report.VerifiedRemovals.Should().BeGreaterThan(0);
        var decrypted = Path.Combine(Path.GetTempPath(), $"excise-xfa-s2-imm-redacted-plain-{Guid.NewGuid():N}.pdf");
        _temp.Add(decrypted);
        QpdfReferenceTool.Decrypt(path, decrypted, string.Empty).Should().BeTrue();
        AssertNoTrace(decrypted, Secret);
        QpdfReferenceTool.XfaPacketObjects(decrypted).Should().BeNull();
    }
}
