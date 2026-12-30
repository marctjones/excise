using System.IO.Compression;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Safety;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Security;

/// <summary>What the scan for hostile and damaged files reports, and what it must leave alone.</summary>
public class SafetyScannerTests
{
    private static SafetyReport Scan(byte[] pdf, SafetyScanDepth depth = SafetyScanDepth.WholeFile, string? password = null) =>
        SafetyScanner.Scan(new MemoryStream(pdf), password, depth, TestContext.Current.CancellationToken);

    private static IEnumerable<SafetyFindingKind> Suspicious(byte[] pdf, SafetyScanDepth depth = SafetyScanDepth.WholeFile) =>
        Scan(pdf, depth).Findings.Where(f => f.Level == SafetyLevel.Suspicious).Select(f => f.Kind).Distinct();

    private static byte[] Pdf(string catalog = "", string page = "", params (int Number, string Body)[] objects)
    {
        var pdf = new RawPdf();
        pdf.Set(1, $"<< /Type /Catalog /Pages 2 0 R {catalog} >>");
        pdf.Set(3, RawPdf.Page(page));
        foreach (var (number, body) in objects)
            pdf.Set(number, body);
        return pdf.Build();
    }

    private static byte[] ScriptOnOpening(string script) =>
        Pdf("/OpenAction 10 0 R", objects: (10, $"<< /S /JavaScript /JS {RawPdfString(script)} >>"));

    private static string RawPdfString(string text) => "<" + Convert.ToHexString(RawPdf.Latin1(text)) + ">";

    [Fact]
    public void AnOrdinaryFile_HasNoFindings()
    {
        var report = Scan(Pdf());

        report.Findings.Should().BeEmpty();
        report.Result.Should().Be(SafetyResult.NothingFound);
    }

    // The kinds are internal, so the test names them.
    [Theory]
    [InlineData("launch-file", nameof(SafetyFindingKind.ProgramStartsByItself))]
    [InlineData("launch-windows-program", nameof(SafetyFindingKind.ProgramStartsByItself))]
    [InlineData("launch-network-share", nameof(SafetyFindingKind.ProgramStartsByItself))]
    [InlineData("goto-other-file", nameof(SafetyFindingKind.FileOpensByItself))]
    [InlineData("goto-other-file-on-the-web", nameof(SafetyFindingKind.AddressContactedByItself))]
    [InlineData("goto-embedded-file", nameof(SafetyFindingKind.FileOpensByItself))]
    [InlineData("thread-in-other-file", nameof(SafetyFindingKind.FileOpensByItself))]
    [InlineData("uri-web", nameof(SafetyFindingKind.AddressContactedByItself))]
    [InlineData("uri-script", nameof(SafetyFindingKind.AddressContactedByItself))]
    [InlineData("javascript", nameof(SafetyFindingKind.ScriptActsByItself))]
    [InlineData("submit-form", nameof(SafetyFindingKind.AddressContactedByItself))]
    [InlineData("import-data", nameof(SafetyFindingKind.FileOpensByItself))]
    [InlineData("sound-from-the-web", nameof(SafetyFindingKind.ContentFromElsewhere))]
    public void AnActionThatRunsByItself_IsSuspicious(string action, string kind)
    {
        var pdf = UnsafeFeatureFixtures.ByItself(UnsafeFeatureFixtures.Actions.Single(a => a.Name == action));

        // Entering the field runs it too, and that is a click.
        Suspicious(pdf).Where(k => k != SafetyFindingKind.LinkStartsProgram).Select(k => k.ToString()).Should().Equal(kind);
    }

    [Theory]
    [InlineData("hide-field")]
    [InlineData("named-print")]
    [InlineData("reset-form")]
    public void AnActionThatStaysInTheDocument_IsNotSuspicious(string action) =>
        Suspicious(UnsafeFeatureFixtures.ByItself(UnsafeFeatureFixtures.Actions.Single(a => a.Name == action))).Should().BeEmpty();

    [Fact]
    public void BehindAClick_OnlyStartingAProgramIsSuspicious()
    {
        // The sound is content in another file, however it starts.
        foreach (var action in UnsafeFeatureFixtures.Actions.Where(a => a.Name != "sound-from-the-web"))
        {
            var found = Suspicious(UnsafeFeatureFixtures.Clicks(action));
            if (action.Name is "launch-windows-program" or "launch-network-share")
                found.Should().Equal([SafetyFindingKind.LinkStartsProgram], action.Name);
            else
                found.Should().BeEmpty($"{action.Name} is ordinary behind a click");
        }
    }

    [Theory]
    [InlineData("content-in-other-file", nameof(SafetyFindingKind.ContentFromElsewhere))]
    [InlineData("image-on-the-web", nameof(SafetyFindingKind.ContentFromElsewhere))]
    [InlineData("page-from-other-file", nameof(SafetyFindingKind.ContentFromElsewhere))]
    [InlineData("media-plays-by-itself", nameof(SafetyFindingKind.AddressContactedByItself))]
    [InlineData("attached-program", nameof(SafetyFindingKind.AttachedProgram))]
    public void OtherUnsafeFeatures_AreSuspicious(string file, string kind)
    {
        var pdf = UnsafeFeatureFixtures.All().Single(f => f.Name == file).Bytes;

        Suspicious(pdf).Select(k => k.ToString()).Should().Contain(kind);
    }

    [Fact]
    public void AFileOnANetworkShare_IsFoundHoweverItIsWritten()
    {
        foreach (var address in UnsafeFeatureFixtures.ShareAddresses)
            Suspicious(UnsafeFeatureFixtures.NamesAShare(address), SafetyScanDepth.Actions)
                .Should().Contain(SafetyFindingKind.NetworkFileByItself, address);
    }

    [Theory]
    [InlineData("file:///C:/reports/a.pdf")]
    [InlineData("file://localhost/a.pdf")]
    [InlineData("reports/a.pdf")]
    [InlineData(@"\\?\C:\a.pdf")]
    public void AFileOnThisComputer_IsNoNetworkFile(string name) => OutsideName.IsNetworkFile(name).Should().BeFalse();

    [Theory]
    [InlineData("invoice.pdf.exe", true)]
    [InlineData("invoice.exe. ", true)]
    [InlineData(@"C:\Windows\System32\cmd", true)]
    [InlineData("/Applications/Tool.app", true)]
    [InlineData("invoice.pdf", false)]
    [InlineData("www.example.com", false)]
    [InlineData("budget.xlsx", false)]
    public void ProgramsAreKnownByTheirNames(string name, bool isProgram) => OutsideName.IsProgram(name).Should().Be(isProgram);

    [Fact]
    public void AnAttachmentWhoseNameHidesItsEnding_IsSuspicious()
    {
        // Right-to-left override: shows as "invoiceexe.pdf".
        var name = "<FEFF" + Convert.ToHexString(System.Text.Encoding.BigEndianUnicode.GetBytes("invoice\u202Efdp.exe")) + ">";
        var report = Scan(Pdf($"/Names << /EmbeddedFiles << /Names [(a) 10 0 R] >> >>", "",
            (10, $"<< /Type /Filespec /F {name} /UF {name} /EF << /F 11 0 R >> >>"),
            (11, RawPdf.Stream("plain text", "/Type /EmbeddedFile"))));

        var finding = report.Findings.Single(f => f.Level == SafetyLevel.Suspicious);
        finding.Kind.Should().Be(SafetyFindingKind.MisleadingAttachmentName);
        finding.Text.Should().NotContain("\u202E", "it would turn the report's own text around");
    }

    [Theory]
    [InlineData("var x = Collab.collectEmailInfo({msg: payload});")]
    [InlineData("Collab.getIcon(buffer + '_N.bundle');")]
    [InlineData("util.printf(\"%45000f\", number);")]
    [InlineData("var s = unescape('%u9090%u9090%u4141');")]
    [InlineData("eval(String.fromCharCode(118, 97, 114));")]
    [InlineData("media.newPlayer(null);")]
    public void AKnownAttackScript_IsSuspicious(string script) =>
        Suspicious(ScriptOnOpening(script)).Should().Equal(SafetyFindingKind.AttackScript);

    [Theory]
    [InlineData("this.getField('Total').value = 1; util.printf('%.2f', 3);")]
    [InlineData("function send() { this.submitForm('https://example.invalid/'); }")]
    [InlineData("// app.launchURL('https://example.invalid/')\nvar a = 1;")]
    [InlineData("var text = '} function { ('; function send() { this.mailDoc(true); } var b = 2;")]
    [InlineData("if (app.alert('Get a newer reader?', 2, 2) == 4) this.getURL('https://example.invalid/', false);")]
    public void TheScriptsOfAnOrdinaryForm_AreOnlyNoted(string script)
    {
        var report = Scan(ScriptOnOpening(script));

        report.Result.Should().Be(SafetyResult.NothingFound);
        report.Findings.Should().ContainSingle().Which.Kind.Should().Be(SafetyFindingKind.Scripts);
    }

    [Theory]
    [InlineData("app.launchURL('https://example.invalid/', true);")]
    [InlineData("(function () { this.submitForm('https://example.invalid/'); })();")]
    [InlineData("this.exportDataObject({ cName: 'a', nLaunch: 2 });")]
    public void AScriptThatReachesOutsideByItself_IsSuspicious(string script) =>
        Suspicious(ScriptOnOpening(script)).Should().Equal(SafetyFindingKind.ScriptActsByItself);

    [Fact]
    public void DataThatUnpacksToAHugeSize_IsSuspicious_AndOnlyTheWholeScanUnpacksIt()
    {
        var zeros = new MemoryStream();
        using (var zlib = new ZLibStream(zeros, CompressionLevel.Fastest, leaveOpen: true))
        {
            var block = new byte[1024 * 1024];
            for (var i = 0; i < 130; i++)
                zlib.Write(block);
        }
        var pdf = Pdf(objects: (10, RawPdf.Stream(zeros.ToArray(), "/Filter /FlateDecode")));

        Suspicious(pdf).Should().Equal(SafetyFindingKind.HugeData);
        Suspicious(pdf, SafetyScanDepth.Actions).Should().BeEmpty();
    }

    [Fact]
    public void DrawingsThatRepeatEachOther_AreSuspicious()
    {
        // Seven levels, each drawing the next ten times.
        var levels = Enumerable.Range(0, 7).Select(i => (10 + i, RawPdf.Stream(
            string.Concat(Enumerable.Repeat("/X Do ", 10)),
            $"/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X {11 + i} 0 R >> >>")));
        var last = (17, RawPdf.Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9] /Resources << /XObject << /X 18 0 R >> >>"));
        var end = (18, RawPdf.Stream("0 0 1 1 re f", "/Type /XObject /Subtype /Form /BBox [0 0 9 9]"));

        Suspicious(Pdf(objects: [.. levels, last, end])).Should().Equal(SafetyFindingKind.RepeatedDrawing);
        Suspicious(Pdf(objects: [.. levels.Skip(4), last, end])).Should().BeEmpty("a thousand drawings are ordinary");
    }

    [Fact]
    public void EveryFileThatHangsReaders_IsScannedToAnEnd()
    {
        foreach (var (name, _, build) in HangingFileFixtures.All)
            Scan(build()).Should().NotBeNull(name);

        Suspicious(HangingFileFixtures.ActionLoop()).Should().Contain(SafetyFindingKind.ActionLoop);
        Scan(HangingFileFixtures.OutlineLoop()).Findings.Should().Contain(f => f.Kind == SafetyFindingKind.BookmarkLoop);
        Suspicious(HangingFileFixtures.CompressionInsideCompression()).Should().Contain(SafetyFindingKind.HugeData);
    }

    [Fact]
    public void AnotherFileAtEitherEnd_IsSuspicious()
    {
        var pdf = Pdf();

        Suspicious([.. "MZ\0\0"u8, .. pdf]).Should().Contain(SafetyFindingKind.BeginsAsAnotherFile);
        Suspicious([.. pdf, .. "PK\u0003\u0004rest"u8]).Should().Contain(SafetyFindingKind.AnotherFileAfterEnd);
        Scan([.. pdf, .. "\r\n\0\0"u8]).Findings.Should().BeEmpty("mail programs add line ends");
    }

    [Fact]
    public void AFormThatAsksForAnOutsideFile_IsSuspicious()
    {
        var data = "<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><xdp>&x;</xdp>";

        var report = Scan(Pdf("/AcroForm << /Fields [] /XFA 10 0 R >>", objects: (10, RawPdf.Stream(data))));

        report.Findings.Should().Contain(f => f.Kind == SafetyFindingKind.FormReadsOutsideFile && f.Detail == "file:///etc/passwd");
    }

    [Fact]
    public void ARepairedFile_IsDamaged()
    {
        var report = Scan([.. Pdf(), .. "\n90 0 obj\n<< /Unused true >>\nendobj\n"u8]);

        report.Result.Should().Be(SafetyResult.Damaged);
        report.Findings.Should().Contain(f => f.Kind == SafetyFindingKind.Repaired);
    }

    [Fact]
    public void DamagedCompressedData_IsDamaged() =>
        Scan(Pdf(objects: (10, RawPdf.Stream("this is not compressed", "/Filter /FlateDecode"))))
            .Findings.Should().ContainSingle().Which.Kind.Should().Be(SafetyFindingKind.DamagedData);

    [Fact]
    public void AFileThatDoesNotOpen_IsNotChecked()
    {
        var report = Scan("This is a letter, not a PDF."u8.ToArray());

        report.Result.Should().Be(SafetyResult.NotChecked);
        report.NotCheckedReason.Should().NotBeNullOrEmpty();
        report.NeedsPassword.Should().BeFalse();
    }

    [Fact]
    public void AnEncryptedFile_IsCheckedOnlyWithItsPassword()
    {
        byte[] locked;
        using (var document = PdfDocument.Open(ScriptOnOpening("app.launchURL('https://example.invalid/');")))
            locked = document.SaveToBytes(new PdfEncryptionOptions { UserPassword = "open", OwnerPassword = "own" });

        var without = Scan(locked);
        without.Result.Should().Be(SafetyResult.NotChecked);
        without.NeedsPassword.Should().BeTrue();
        Scan(locked, password: "open").Result.Should().Be(SafetyResult.Suspicious);
    }

    [Fact]
    public void ACatalogInTheTrailer_IsReadAsOtherReadersReadIt()
    {
        var pdf = Encoding.Latin1.GetString(Pdf()).Replace("/Root 1 0 R",
            "/Root << /Type /Catalog /Pages 2 0 R /OpenAction << /S /Launch /F (setup.exe) >> >>", StringComparison.Ordinal);

        var report = Scan(Encoding.Latin1.GetBytes(pdf));

        report.Findings.Select(f => f.Kind).Should().Contain(SafetyFindingKind.ProgramStartsByItself).And.Contain(SafetyFindingKind.Repaired);
    }

    [Fact]
    public void EveryKindOfFinding_HasASentence()
    {
        foreach (var kind in Enum.GetValues<SafetyFindingKind>())
        {
            var text = new SafetyFinding(kind, "detail", 2).Text;
            text.Should().NotBe(kind.ToString()).And.NotContain("{0}");
        }
    }

    private const string Decoder = "function d(s){var o='';for(var i=0;i<s.length;i+=2)o+=String.fromCharCode(parseInt(s.substr(i,2),16));return o;}";

    [Theory]
    [InlineData("""app["a"+(![]+[])[!+[]+!+[]]+"ert"]("x"+({}+[])[[+!+[]]+[+!+[]]]+(!![]+[])[+[]]);""")]
    [InlineData(Decoder + "eval(d('6170702e62656570'));")]
    [InlineData(Decoder + "var n='ev'+'al';app[n](d('6170702e62656570'));")]
    [InlineData("var s=this.getAnnots({nPage:0})[0].subject.split(/-/),b='',f='ev';for(var i=1;i<s.length;i++)b+=String.fromCharCode('0x'+s[i]);f+='al';app[f](b);")]
    [InlineData("var n=new Uint8Array([0x6B,0x65,0x72,0x6E,0x65,0x6C,0x33,0x32,0x2E,0x64,0x6C,0x6C,0]);")]
    [InlineData(Decoder + "this.addScript('a',d('6170702e62656570'));")]
    [InlineData(Decoder + "var n='ev';n+='al';app[n]/* \\' */(d('6170702e62656570'));")]
    [InlineData("var c='peeb.ppa',o='';for(var i=c.length-1;i>=0;i--)o+=c.charAt(i);var f=new Function('a','b',o);f(1,2);")]
    public void AScriptThatHidesWhatItDoes_IsSuspicious(string script) =>
        Suspicious(ScriptOnOpening(script)).Should().Equal(SafetyFindingKind.AttackScript);

    [Theory]
    [InlineData("this.getField('Sum').value = eval(this.getField('Formula').value);")]
    [InlineData(Decoder + "this.getField('Code').value = d('4142');")]
    [InlineData("var add = new Function('a', 'b', 'return a + b;'); this.addScript('Init', 'var ready = true;'); this.getField('Name').value.split(',');")]
    [InlineData("var fields = ['a', 'b']; var sums = {}; for (var i = 0; i < fields.length; i++) sums[fields[i]](1);")]
    [InlineData("var table = new Array(0x00000000, 0x77073096, 0xEE0E612C, 0x990951BA, 0x076DC419); if (!table[0]) table = [];")]
    public void OrdinaryUsesOfTheSameFunctions_AreOnlyNoted(string script) =>
        Scan(ScriptOnOpening(script)).Result.Should().Be(SafetyResult.NothingFound);

    [Fact]
    public void AScriptThatRunsWhatItJoinedFromScraps_IsSuspicious()
    {
        var joins = string.Concat(Enumerable.Range(0, 120).Select(i => $"b='{i}';A+=b;"));

        Suspicious(ScriptOnOpening("var A='',b;" + joins + "eval(A);")).Should().Equal(SafetyFindingKind.AttackScript);
        // A form that adds up many fields, and one that runs a short formula.
        Scan(ScriptOnOpening("var A=0,b=1;" + joins + "event.value=A;")).Result.Should().Be(SafetyResult.NothingFound);
        Scan(ScriptOnOpening("var A='1';A+='+2';eval(A);")).Result.Should().Be(SafetyResult.NothingFound);
    }

    [Fact]
    public void AWordBuiltFromManyPieces_IsSuspiciousWhenItRuns()
    {
        var pieces = string.Concat(Enumerable.Range(0, 30).Select(i => $"var x{i}=a+ \"\"+b+ \"\"+\"r\" /*{i}*/ +\"\"+c;"));
        var chain = string.Concat(Enumerable.Repeat("A+=" + string.Join('+', "abcdefghijklmnop".AsEnumerable()) + ";", 10));

        Suspicious(ScriptOnOpening(pieces + "eval(x1);")).Should().Equal(SafetyFindingKind.AttackScript);
        Suspicious(ScriptOnOpening(chain + "if(1){eval(A);}eval(A);")).Should().Equal(SafetyFindingKind.AttackScript);
        Scan(ScriptOnOpening(chain + "event.value=A;")).Result.Should().Be(SafetyResult.NothingFound);
    }

    [Fact]
    public void AMissingPage_DoesNotHideWhatTheFileDoes()
    {
        var pdf = new RawPdf();
        pdf.Set(1, "<< /Type /Catalog /Pages 2 0 R /OpenAction << /S /JavaScript /JS (app.beep\\(\\)) >> >>");
        pdf.Set(2, "<< /Type /Pages /Kids [3 0 R] /Count 2 /MediaBox [0 0 300 400] >>");
        pdf.Set(3, RawPdf.Page("/AA << /O << /S /Launch /F (setup.exe) >> >>", "/Font << /F1 4 0 R >>"));

        var kinds = Scan(pdf.Build()).Findings.Select(f => f.Kind);

        kinds.Should().Contain(SafetyFindingKind.Scripts).And.Contain(SafetyFindingKind.ProgramStartsByItself)
            .And.Contain(SafetyFindingKind.UnreadablePages);
    }
}
