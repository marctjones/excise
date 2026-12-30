using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Redaction;
using Excise.TestSupport;
using Excise.Xfa;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential.Xfa;

/// <summary>
/// #2019 / #2033: picture clauses on the real forms, read back by tools that are not excise (qpdf's decoded
/// dump of every object, mutool's text, the inflating byte scanner). A value is filled, saved and the file
/// reopened; then, per XFA 3.3:
/// <list type="bullet">
/// <item>the datasets packet holds the bind picture's local text (p176, "the bind picture is used in the
/// reverse direction to convert the data from canonical format into local format");</item>
/// <item>the generated widget's <c>/V</c> holds the canonical value (p152, decision 19);</item>
/// <item>the page shows the format picture's text (p164 Rule 3).</item>
/// </list>
/// pdf.js (5.4.530) was run on the same filled files by hand (scripts/xfa-pdfjs-field-boxes.mjs after
/// emptying <c>/AcroForm /Fields</c> in a test copy, #2036). It applies no picture clause at all: its binder
/// reads <c>bind.picture</c> and never uses it, and it draws the data text, or <c>parseFloat</c> of it in a
/// numeric field. So it agrees with excise where the data text equals the formatted text (the dates, the
/// telephone number, IMM's <c>num{99}</c>) and differs, by design, everywhere a picture changes the text:
/// Ohio's 29 totals (pdf.js "0", excise "$0.00" from <c>num.currency{}</c> in the form's en_US localeSet),
/// IMM's postal code ("123456789" against <c>text{99999-9999}</c>'s "12345-6789"), and data written through
/// a grouping or currency bind picture ("12,345" reads as 12 in pdf.js; " $12.500 " as nothing). Those rows
/// are pinned here against the spec, not against pdf.js.
/// </summary>
[Trait("Kind", "Oracle")]
public class XfaPictureOracleTests : IDisposable
{
    private readonly List<string> _temp = new();

    public void Dispose()
    {
        foreach (var path in _temp)
        {
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    private static void RequireTools()
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed");
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf not installed");
    }

    private static byte[] Corpus(string name)
    {
        var source = TestRepoLayout.FindFile("test-pdfs", "xfa-real", name + ".pdf");
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason(
            "xfa-real corpus (scripts/download-xfa-real-corpus.sh)", $"test-pdfs/xfa-real/{name}.pdf"));
        return File.ReadAllBytes(source!);
    }

    private static PdfDocument LaidOut(byte[] bytes)
    {
        var document = PdfDocument.Open(bytes);
        var result = document.ApplyXfaLayout(cancellationToken: TestContext.Current.CancellationToken);
        result.Status.Should().Be(XfaLayoutStatus.LaidOut, result.FailureReason);
        return document;
    }

    private static void Set(PdfDocument document, string name, string value) => document.GetAcroForm()!.FindField(name)!.SetValue(value);

    private string Save(PdfDocument document, string tag)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-xfa-picture-{tag}-{Guid.NewGuid():N}.pdf");
        _temp.Add(path);
        document.Save(path, document.IsEncrypted ? document.GetReEncryptionOptions(string.Empty) : null);
        return path;
    }

    /// <summary>qpdf's decoded dump of every object (decrypted with the empty user password when needed).</summary>
    private string Dump(string path)
    {
        var plain = path;
        if (QpdfReferenceTool.IsEncrypted(path) == true)
        {
            plain = path + ".plain.pdf";
            _temp.Add(plain);
            QpdfReferenceTool.Decrypt(path, plain, string.Empty).Should().BeTrue();
        }
        return Encoding.UTF8.GetString(QpdfReferenceTool.DecodedObjectDump(plain)!);
    }

    /// <summary>The value excise reads back from the reopened file's field.</summary>
    private static string? Reopened(string path, string name)
    {
        using var document = PdfDocument.Open(path);
        return document.GetAcroForm()!.FindField(name)!.Value;
    }

    // ===================================================================== Ohio (en_US localeSet)

    private const string OhioDate = "ElectCollect[0].Voting_Equipment_Voter_Registration_System[0].Voting_Equipment[0].Voting_System_First_Used_Date[0]";
    private const string OhioVoters = "ElectCollect[0].Statistics[0].Number_of_Registered_Voters[0]";
    private const string OhioPhone = "ElectCollect[0].FinalSteps[0].Submitter[0].Phone[0]";
    private const string OhioFee = "ElectCollect[0].Election_Statistical_Information[0].Filing_Fees[0].Filing_Fees_Primary[0]";

    [Fact]
    public void Ohio_FillSaveReopen_DataIsBindLocal_VIsCanonical_PageIsFormatted()
    {
        RequireTools();
        using var document = LaidOut(Corpus("ohio-expense-report"));
        Set(document, OhioDate, "2026-10-20");        // bind and format date{MM/DD/YYYY}
        Set(document, OhioVoters, "12345");           // bind and format num.integer{}
        Set(document, OhioPhone, "6145551234");       // bind and format text{'('999')' 999-9999}
        Set(document, OhioFee, "1234.5");             // format num.currency{} only
        var path = Save(document, "ohio");

        var dump = Dump(path);
        dump.Should().Contain("<Voting_System_First_Used_Date>10/20/2026</Voting_System_First_Used_Date>");
        dump.Should().Contain("<Number_of_Registered_Voters>12,345</Number_of_Registered_Voters>");
        dump.Should().Contain("<Phone>(614) 555-1234</Phone>");
        dump.Should().Contain("<Filing_Fees_Primary>1234.5</Filing_Fees_Primary>", "no bind picture: the data is canonical");
        foreach (var v in new[] { "/V (2026-10-20)", "/V (12345)", "/V (6145551234)", "/V (1234.5)" })
            dump.Should().Contain(v, "the generated widget holds the canonical value");

        Reopened(path, OhioDate).Should().Be("2026-10-20");
        Reopened(path, OhioPhone).Should().Be("6145551234");

        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("12,345");
        MutoolTextExtractor.ExtractPage(path, 2).Should().Contain("$1,234.50");
        MutoolTextExtractor.ExtractPage(path, 5).Should().Contain("10/20/2026");
        MutoolTextExtractor.ExtractPage(path, 9).Should().Contain("(614) 555-1234");
    }

    [Fact]
    public void Ohio_Unfilled_TheTotalsAreDrawnThroughTheirCurrencyPicture()
    {
        // The datasets hold 0.00000000 for 29 calculated totals whose format picture is num.currency{}.
        RequireTools();
        using var document = LaidOut(Corpus("ohio-expense-report"));
        var path = Save(document, "ohio-totals");

        var text = string.Concat(Enumerable.Range(1, 9).Select(p => MutoolTextExtractor.ExtractPage(path, p)));
        text.Should().NotContain("0.00000000");
        CountOf(text, "$0.00").Should().Be(29);
        Dump(path).Should().Contain("/V (0.00000000)", "the widget's /V stays canonical");
    }

    private static int CountOf(string text, string term)
    {
        int count = 0;
        for (int i = text.IndexOf(term, StringComparison.Ordinal); i >= 0; i = text.IndexOf(term, i + term.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    // ============================================================== IMM 5257e (encrypted, en_US)

    private const string ImmFrom = "form1[0].Page1[0].PersonalDetails[0].CurrentCOR[0].Row2[0].FromDate[0]";
    private const string ImmMonth = "form1[0].Page1[0].PersonalDetails[0].DOBMonth[0]";
    private const string ImmPostal = "form1[0].Page2[0].ContactInformation[0].contact[0].AddressRow2[0].PostalCode[0].PostalCode[0]";

    [Fact]
    public void Imm5257e_FillSaveReopen_DataIsBindLocal_VIsCanonical_PageIsFormatted()
    {
        RequireTools();
        using var document = LaidOut(Corpus("imm5257e"));
        Set(document, ImmFrom, "2026/10/20");       // read through the ui picture date{YYYY/MM/DD} (p163 Rule 2)
        Set(document, ImmMonth, "7");               // bind and format num{99}
        Set(document, ImmPostal, "123456789");      // bind text{999999999}|..., format text{99999-9999}|...
        var path = Save(document, "imm");

        var dump = Dump(path);
        dump.Should().Contain("<FromDate>2026-10-20</FromDate>");
        dump.Should().Contain("<DOBMonth>07</DOBMonth>");
        dump.Should().Contain("<PostalCode>123456789</PostalCode>");
        Reopened(path, ImmMonth).Should().Be("7", "canonical: the bind picture's leading zero is local form");
        Reopened(path, ImmPostal).Should().Be("123456789");

        MutoolTextExtractor.ExtractPage(path, 1, string.Empty).Should().Contain("2026-10-20");
        var page2 = MutoolTextExtractor.ExtractPage(path, 2, string.Empty);
        page2.Should().Contain("12345-6789", "the format picture's first alternative");
        page2.Should().NotContain("123456789");
    }

    // ============================================================== HSBC (fr_FR localeSet)

    [Fact]
    public void Hsbc_FormatPictureOnly_DataStaysCanonical_PageIsZeroPadded()
    {
        RequireTools();
        using var document = LaidOut(Corpus("hsbc-cloture-compte"));
        const string Code = "formulaire1[0].page1[0].SF_Head[0].SF_Name[0].Codeguichet[0]";   // format num{99999}
        Set(document, Code, "123");
        var path = Save(document, "hsbc");

        Dump(path).Should().Contain("<Codeguichet>123</Codeguichet>");
        Reopened(path, Code).Should().Be("123");
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("00123");
    }

    // ===================================================== redaction of a formatted value (#2033)

    /// <summary>
    /// Amount draws "$4,321.50" (format), its data holds "4,321.50" (bind) and its /V the canonical "4321.50"
    /// (read back from the data through the bind picture); Twin, a hidden text field, binds the same data node
    /// through dataRef and so holds the bind-local text. A term redaction of what the page shows must leave none of the
    /// three forms anywhere (decisions 5 and 17: the generated fields are flattened, then /XFA is removed).
    /// </summary>
    private static byte[] AmountForm() => XfaTestForms.BuildPdf(
        XfaTestForms.Template(
            "<subform name=\"S\" x=\"0in\" y=\"0in\" w=\"8in\" h=\"2in\">"
            + "<field name=\"Amount\" x=\"1in\" y=\"1in\" w=\"4in\" h=\"0.4in\"><ui><numericEdit/></ui>"
            + "<bind><picture>num{z,zz9.99}</picture></bind>"
            + "<format><picture>num{$z,zz9.99}</picture></format></field></subform>"
            + "<subform name=\"T\" x=\"0in\" y=\"3in\" w=\"8in\" h=\"2in\">"
            + "<field name=\"Twin\" presence=\"hidden\" x=\"1in\" y=\"0in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui>"
            + "<bind match=\"dataRef\" ref=\"$record.S.Amount\"/></field></subform>"
            + "<field name=\"Note\" x=\"1in\" y=\"6in\" w=\"4in\" h=\"0.4in\"><ui><textEdit/></ui></field>",
            layout: "position"),
        XfaTestForms.Data("<S><Amount/></S><Note>kept</Note>"));

    private const string Amount = "form1[0].S[0].Amount[0]";

    private static void AssertForms(string path, bool present)
    {
        var bytes = File.ReadAllBytes(path);
        foreach (var term in new[] { "4321.5", "4,321.50" })
        {
            var hits = SavedPdfLeakScanner.FindTerm(bytes, term);
            if (present)
                hits.Should().NotBeEmpty($"the file carries {term}");
            else
                hits.Should().BeEmpty($"no carrier keeps {term}");
        }
    }

    [Fact]
    public void TermRedactionOfTheDrawnText_LeavesNeitherTheCanonicalNorTheLocalValue()
    {
        RequireTools();
        using var document = LaidOut(AmountForm());
        Set(document, Amount, "4321.5");
        MutoolTextExtractor.ExtractPage(Save(document, "amount-filled"), 1).Should().Contain("$4,321.50");

        var report = document.RedactText("$4,321.50", RedactionOptions.Default);
        var path = Save(document, "amount-redacted");

        report.VerifiedRemovals.Should().BeGreaterThan(0);
        AssertForms(path, present: false);
        MutoolTextExtractor.ExtractPage(path, 1).Should().NotContain("4,321").And.Contain("kept");
        QpdfReferenceTool.XfaPacketObjects(path).Should().BeNull();
    }

    /// <summary>
    /// The canonical value is stored (<c>/V (4321.50)</c>) but never drawn: the page shows "$4,321.50". A term
    /// redaction of the stored form must still leave no carrier holding it, though the page text has no hit.
    /// Planted_NoRedaction_TheScannerSeesTheCanonicalAndTheLocalValue shows the scanner finds it otherwise.
    /// </summary>
    [Fact]
    public void TermRedactionOfTheUndrawnCanonicalValue_LeavesNoCarrierHoldingIt()
    {
        RequireTools();
        using var document = LaidOut(AmountForm());
        Set(document, Amount, "4321.5");
        var filled = Save(document, "amount-undrawn-filled");
        MutoolTextExtractor.ExtractPage(filled, 1).Should().Contain("$4,321.50").And.NotContain("4321.50",
            "fixture sanity: the canonical form is stored, not drawn");
        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(filled), "4321.50").Should().NotBeEmpty("fixture sanity: /V holds it");

        var report = document.RedactText("4321.50", RedactionOptions.Default);
        var path = Save(document, "amount-undrawn-redacted");

        SavedPdfLeakScanner.FindTerm(File.ReadAllBytes(path), "4321.50").Should().BeEmpty(
            "no carrier keeps the redacted term, drawn or not (report: {0} removals, carriers {1})",
            report.VerifiedRemovals, string.Join("; ", report.Carriers.Select(c => c.ToString())));
        Encoding.Latin1.GetString(QpdfReferenceTool.DecodedObjectDump(path)!).Should().NotContain("4321.50");
        MutoolTextExtractor.ExtractPage(path, 1).Should().Contain("kept");
    }

    [Fact]
    public void Planted_NoRedaction_TheScannerSeesTheCanonicalAndTheLocalValue()
    {
        RequireTools();
        using var document = LaidOut(AmountForm());
        Set(document, Amount, "4321.5");
        var path = Save(document, "amount-plant");

        AssertForms(path, present: true);
        Dump(path).Should().Contain("/V (4321.50)").And.Contain("/V (4,321.50)").And.Contain("<Amount>4,321.50</Amount>");
    }
}
