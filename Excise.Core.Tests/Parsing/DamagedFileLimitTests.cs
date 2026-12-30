using System.Globalization;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Fonts;
using Excise.HiddenContent;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Filters.Jbig2;
using Excise.Objects.IO;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.Xfa.FormCalc;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// The limits that keep a damaged file from costing far more time or memory than its size
/// (#2646 to #2654). Each test also shows, where it is cheap, that ordinary input is untouched.
/// </summary>
[Trait("Kind", "Unit")]
public class DamagedFileLimitTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(20);

    private const string Catalog = "<< /Type /Catalog /Pages 2 0 R >>";
    private const string Pages = "<< /Type /Pages /Kids [3 0 R] /Count 1 >>";
    private const string Page = "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] >>";

    /// <summary>1.4 KB can hold millions of commands. Whoever needs all of them is refused before memory runs out.</summary>
    [Fact]
    public void AContentStreamOfTooManyCommands_IsRefused()
    {
        var content = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("q Q ", 2_600_000)));

        var parse = () => new Excise.Content.ContentStreamParser(content) { ComputeOperatorMetadata = false }.Parse();

        parse.Should().Throw<PdfParseException>().Which.IsResourceGuard.Should().BeTrue();
    }

    /// <summary>A page of a size no page has gets the size of one that states none, as in other readers.</summary>
    [Theory]
    [InlineData("[0 0 1e30 1e30]", 612)]
    [InlineData("[0 0 200000 200000]", 200000)]
    public void APageOfAnAbsurdSize_GetsTheDefault(string box, double width)
    {
        using var document = PdfDocument.Open(Excise.TestSupport.RawPdf.FromObjects(
            [Catalog, Pages, $"<< /Type /Page /Parent 2 0 R /MediaBox {box} >>"]));

        document.GetPage(1).MediaBox.Width.Should().Be(width);
    }

    // #2646 ------------------------------------------------------------------

    [Fact]
    public void ToUnicodeCMap_AtTheEntryLimitIsRead_PastItIsRefusedWhole()
    {
        // Each range maps 65,536 codes to U+10000 and up.
        var atLimit = ToUnicodeCMapParser.ParseDetailed(BfRanges("<0000> <FFFF> <D800DC00>", 16));
        atLimit.Mapping.Should().HaveCount(65536);
        atLimit.IsTooLarge.Should().BeFalse();
        atLimit.IsDamaged.Should().BeFalse();

        var past = ToUnicodeCMapParser.ParseDetailed(BfRanges("<0000> <FFFF> <D800DC00>", 17));
        past.IsTooLarge.Should().BeTrue();
        past.IsDamaged.Should().BeTrue("redaction reports a map it could not read");
        past.Mapping.Should().BeEmpty("a map cut short would decode some codes and hide the rest");
        past.CodespaceRanges.Should().ContainSingle("the code lengths are still known");
    }

    [Fact]
    public async Task ToUnicodeCMap_RangeEndingAtTheLargestCode_Ends()
    {
        await AdversarialInputContract.WithinBudget("#2646", Budget, () =>
            ToUnicodeCMapParser.Parse(BfRanges("<7FFFFFFE> <7FFFFFFF> <0041>", 1))
                .Should().BeEquivalentTo(new Dictionary<int, string> { [0x7FFFFFFE] = "A", [int.MaxValue] = "B" }));
    }

    private static byte[] BfRanges(string range, int count) => Encoding.ASCII.GetBytes(
        "begincmap 1 begincodespacerange <0000> <FFFF> endcodespacerange\n"
        + $"{count} beginbfrange\n" + string.Concat(Enumerable.Repeat(range + "\n", count)) + "endbfrange endcmap");

    // #2648 ------------------------------------------------------------------

    [Fact]
    public async Task PageTree_WhoseNodesRepeatTheirKids_StopsAtTheLimit()
    {
        // 16 levels, each listing the next twice: 65,536 paths to one page.
        var bodies = new List<string> { Catalog };
        for (var level = 0; level < 16; level++)
            bodies.Add($"<< /Type /Pages /Kids [{level + 3} 0 R {level + 3} 0 R] /Count 1 >>");
        bodies.Add("<< /Type /Page /MediaBox [0 0 200 200] >>");
        var pdf = Pdf(bodies);

        await AdversarialInputContract.WithinBudget("#2648", Budget, () =>
        {
            using var doc = PdfDocument.Open(pdf);
            doc.PageCount.Should().BeInRange(1, PageCollection.MaxRepeatedNodeVisits + 1);
        });
    }

    [Fact]
    public void Actions_ThatShareTheirFollowers_AreCutOffAtTheLimit()
    {
        var bodies = new List<string> { "<< /Type /Catalog /Pages 2 0 R /OpenAction 4 0 R >>", Pages, Page };
        for (var level = 0; level < 14; level++)
            bodies.Add($"<< /S /Named /N /NextPage /Next [{level + 5} 0 R {level + 5} 0 R] >>");
        bodies.Add("<< /S /Named /N /NextPage >>");

        using var doc = PdfDocument.Open(Pdf(bodies));

        CountActions(doc.OpenAction!).Should().Be(PdfActionParser.MaxActions);
    }

    private static int CountActions(PdfAction action) => 1 + (action.Next?.Sum(CountActions) ?? 0);

    // #2649 ------------------------------------------------------------------

    [Fact]
    public void ColorSpace_ThatNamesItselfAsItsBase_Ends()
    {
        using var doc = PdfDocument.Open(Pdf(
            [Catalog, Pages, Page, "[/Indexed 4 0 R 1 <0001>]", "[/Indexed [/Separation /Gold /DeviceCMYK 6 0 R] 1 <00FF>]",
             "<< /FunctionType 2 /Domain [0 1] /N 1 /C0 [0 0 0 0] /C1 [0 0 1 0] >>"]));

        PdfColorSpace.Parse(new PdfReference(4, 0), doc).Type.Should().Be(PdfColorSpaceType.Indexed);
        PdfColorSpace.Parse(new PdfReference(5, 0), doc).IsUsable.Should().BeTrue("two levels are ordinary");
    }

    [Fact]
    public void StreamLengths_ThatDependOnEachOther_AreFoundByTheEndMarker()
    {
        const int streams = 3000;
        var bodies = new List<string> { Catalog, Pages, Page };
        for (var i = 0; i < streams; i++)
            bodies.Add($"<< /Length {i + 5} 0 R >>\nstream\nbody{i}\nendstream");
        bodies.Add("5");

        using var doc = PdfDocument.Open(Pdf(bodies));

        ((PdfStream)doc.GetObject(4)!).EncodedData.Should().Equal(Encoding.ASCII.GetBytes("body0"));
    }

    [Fact]
    public void FormCalc_LongElseIfListRuns_ButNotAnEndlessOne()
    {
        static string Script(int branches) => "if (0) then 0 "
            + string.Concat(Enumerable.Range(1, branches).Select(i => $"elseif ({(i == branches ? 1 : 0)}) then {i} ")) + "endif";

        FormCalcValue.ToNumber(FormCalcInterpreter.Evaluate(Script(FormCalcParser.MaxElseIfs), null!, null))
            .Should().Be(FormCalcParser.MaxElseIfs);

        var act = () => FormCalcParser.Parse(Script(FormCalcParser.MaxElseIfs + 1));
        act.Should().Throw<Exception>().WithMessage("*elseif*");
    }

    // #2650 ------------------------------------------------------------------

    [Fact]
    public async Task Jbig2_SegmentLongerThanTheData_EndsThePage()
    {
        // An extension segment (type 62) that states the largest length a signed number holds.
        byte[] data = [0, 0, 0, 0, 62, 0, 1, 0x7F, 0xFF, 0xFF, 0xFF, 1, 2, 3];

        await AdversarialInputContract.WithinBudget("#2650", Budget, () =>
            new Jbig2PageDecoder(8, 1).DecodePage(data).Should().Equal([0]));
    }

    // #2651 ------------------------------------------------------------------

    [Theory]
    [InlineData(100_000_000, 1)]
    [InlineData(3, 3)] // a few pages missing is ordinary damage, and is still reported as stated
    public void PageCount_FarBeyondTheFile_IsNotBelieved(int stated, int expected)
    {
        using var doc = PdfDocument.Open(Pdf([Catalog, $"<< /Type /Pages /Kids [3 0 R] /Count {stated} >>", Page]));

        doc.PageCount.Should().Be(expected);
    }

    [Theory]
    [InlineData("1.4", "\nxref\n0 4\n")]
    [InlineData("1.7", "/Index")]
    public void Save_WithOneVeryHighObjectNumber_ListsOnlyTheObjectsThere(string version, string marker)
    {
        const int high = 3_000_000;
        var pdf = Pdf(["<< /Type /Catalog /Pages 2 0 R /Extra 3000000 0 R >>", Pages, Page], version, (high, "(kept)"));

        using var doc = PdfDocument.Open(pdf);
        var saved = doc.SaveToBytes();

        saved.Length.Should().BeLessThan(5000);
        Encoding.Latin1.GetString(saved).Should().Contain(marker);
        using var again = PdfDocument.Open(saved);
        again.LoadWarnings.Should().BeEmpty();
        again.PageCount.Should().Be(1);
        ((PdfString)again.GetObject(high)!).Value.Should().Be("kept");
    }

    [Fact]
    public void ObjectStream_WhoseEntriesShareOneLongObject_StopsBeingRead()
    {
        // 400 entries that all start at the same 20,000-element array: 16 MB read for a 44 KB stream.
        const int entries = 400;
        const int first = 10;
        var body = "[" + string.Concat(Enumerable.Repeat("1 ", 20_000)) + "]";
        var index = string.Concat(Enumerable.Range(first, entries).Select(n => $"{n} 0 "));
        var pdf = PdfWithObjectStream(index, body, first, entries);

        using var doc = PdfDocument.Open(pdf);
        doc.GetObject(first).Should().BeOfType<PdfArray>("the first one is an ordinary object");

        var read = Enumerable.Range(first, entries).Count(n => TryGet(doc, n) is PdfArray);
        read.Should().BeLessThan(100);
    }

    private static PdfObject? TryGet(PdfDocument doc, int number)
    {
        try { return doc.GetObject(number); }
        catch (Excise.Objects.Parsing.PdfParseException) { return null; }
    }

    // #2652 ------------------------------------------------------------------

    [Fact]
    public void Repair_ObjectWithoutItsEndMarker_DoesNotRunIntoTheNext()
    {
        // No table and no trailer. Object 9 never ends, and the catalog comes right after it.
        var pdf = Encoding.ASCII.GetBytes(
            $"%PDF-1.4\n2 0 obj\n{Pages}\nendobj\n3 0 obj\n{Page}\nendobj\n9 0 obj\n<< /A 1 >>\n1 0 obj\n{Catalog}\nendobj\n");

        using var doc = PdfDocument.Open(pdf);

        doc.PageCount.Should().Be(1);
    }

    [Fact]
    public async Task Repair_ManyUnfinishedTrailers_IsBounded()
    {
        var text = new StringBuilder($"%PDF-1.4\n1 0 obj\n{Catalog}\nendobj\n2 0 obj\n{Pages}\nendobj\n3 0 obj\n{Page}\nendobj\n");
        for (var i = 0; i < 6000; i++)
            text.Append("trailer\n<< /A 1 /B (x) >>\n[\n");
        var pdf = Encoding.ASCII.GetBytes(text.ToString());

        await AdversarialInputContract.WithinBudget("#2652", Budget, () =>
        {
            using var doc = PdfDocument.Open(pdf);
            doc.PageCount.Should().Be(1, "the catalog is still found by the object scan");
        });
    }

    // #2647 ------------------------------------------------------------------

    [Fact]
    public void Recovery_FieldValueAndStructureKidsThatHoldThemselves_AreReadOnce()
    {
        using var doc = PdfDocument.Open(Pdf(
            ["<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] >> /StructTreeRoot << /Type /StructTreeRoot /K 6 0 R >> >>",
             Pages, Page,
             "<< /FT /Ch /T (f) /V 5 0 R >>", "[(FIELDVALUE) 5 0 R]",
             "[6 0 R 7 0 R]", "<< /S /Span /Alt (ALTTEXT) /Pg 3 0 R /K 6 0 R >>"]));

        var found = CarrierTextRecovery.Scan(doc);

        found.Should().ContainSingle(f => f.Text == "FIELDVALUE");
        found.Should().ContainSingle(f => f.Text == "ALTTEXT");
    }

    [Fact]
    public async Task Redaction_FollowsArraysThatHoldThemselves_AndStillScrubsWhatTheyReach()
    {
        const string text = "BT /F1 12 Tf 20 100 Td (SECRETWORD) Tj ET";
        var pdf = Pdf(
            ["<< /Type /Catalog /Pages 2 0 R /OpenAction 6 0 R /StructTreeRoot << /Type /StructTreeRoot /K 8 0 R >> >>",
             Pages,
             "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> "
                + "/Annots [<< /Type /Annot /Subtype /Link /Rect [150 150 160 160] /A 10 0 R >>] >>",
             $"<< /Length {text.Length} >>\nstream\n{text}\nendstream",
             "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
             "[7 0 R 6 0 R]", "<< /S /JavaScript /JS (app.alert\\(SECRETWORD\\)) >>",
             "[9 0 R 8 0 R]", "<< /Type /StructElem /S /Span /Alt (SECRETWORD) /Pg 3 0 R /K 8 0 R >>",
             "[11 0 R 10 0 R]", "<< /S /URI /URI (https://example.com/SECRETWORD) >>"]);

        await AdversarialInputContract.WithinBudget("#2647", Budget, () =>
        {
            using var doc = PdfDocument.Open(pdf);
            doc.RedactText("SECRETWORD", RedactionOptions.Default);

            Excise.TestSupport.SavedPdfLeakScanner.FindTerm(doc.SaveToBytes(), "SECRETWORD").Should().BeEmpty();
        });
    }

    [Fact]
    public async Task Redaction_OfFormsThatMultiply_IsRefused_NotReportedAsDone()
    {
        // Seven levels, each drawing the next twice; the padding makes every copy costly to count, not to run.
        const int levels = 7;
        var padding = new string(' ', 1_600_000);
        var bodies = new List<string>
        {
            Catalog, Pages,
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Contents 4 0 R /Resources << /XObject << /X 5 0 R >> >> >>",
            "<< /Length 5 >>\nstream\n/X Do\nendstream",
        };
        for (var level = 0; level < levels; level++)
        {
            var last = level == levels - 1;
            var content = last ? "0 0 50 50 re f" + padding : "/X Do /X Do";
            var next = last ? "" : $"/XObject << /X {level + 6} 0 R >>";
            bodies.Add($"<< /Type /XObject /Subtype /Form /BBox [0 0 200 200] /Resources << {next} >> /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        await AdversarialInputContract.WithinBudget("#2648", TimeSpan.FromSeconds(60), () =>
        {
            using var doc = PdfDocument.Open(Pdf(bodies));
            var act = () => doc.GetPage(1).RedactArea(new PdfRectangle(0, 0, 100, 100), RedactionOptions.Default);
            act.Should().Throw<PdfParseException>().WithMessage("*#2648*");
        });
    }

    // #2653 ------------------------------------------------------------------

    [Fact]
    public void FormData_NestedNodesMatchedAtEveryLevel_AreKeptOnceInOrder()
    {
        // 12 nested groups: four ".." steps would list the same nodes thousands of times.
        var root = new System.Xml.Linq.XElement("root");
        var inner = root;
        for (var level = 0; level < 12; level++)
        {
            var group = new System.Xml.Linq.XElement("g", new System.Xml.Linq.XAttribute("n", level));
            inner.Add(group);
            inner = group;
        }

        var found = Excise.Xfa.XfaSom.Evaluate("$record..g[*]..g[*]..g[*]..g[*]", null, root,
            new Excise.Xfa.XfaBudget(TimeSpan.FromSeconds(20), CancellationToken.None));

        found.Select(e => (int)e.Attribute("n")!).Should().Equal(Enumerable.Range(3, 9));
    }

    // #2654 ------------------------------------------------------------------

    [Fact]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void Save_OverAFile_KeepsTheTemporaryPrivate_ThenRestoresTheMode()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix mode bits do not exist on Windows");
        const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode shared = ownerOnly | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        var dir = Directory.CreateTempSubdirectory("excise-mode-").FullName;
        try
        {
            var path = Path.Combine(dir, "a.pdf");
            File.WriteAllText(path, "old");
            File.SetUnixFileMode(path, shared);

            AtomicFileReplace.Write(path, stream =>
            {
                File.GetUnixFileMode(((FileStream)stream).Name).Should().Be(ownerOnly);
                stream.Write("new"u8);
            });

            File.ReadAllText(path).Should().Be("new");
            File.GetUnixFileMode(path).Should().Be(shared);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // Files ------------------------------------------------------------------

    /// <summary>The bodies as objects 1, 2, …, and optionally one more under a number of its own.</summary>
    private static byte[] Pdf(IReadOnlyList<string> bodies, string version = "1.4", (int Number, string Body)? extra = null)
    {
        var sb = new StringBuilder($"%PDF-{version}\n");
        var table = new StringBuilder($"xref\n0 {bodies.Count + 1}\n0000000000 65535 f \n");
        for (var i = 0; i < bodies.Count; i++)
        {
            table.Append(CultureInfo.InvariantCulture, $"{sb.Length:D10} 00000 n \n");
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        if (extra is { } e)
        {
            table.Append(CultureInfo.InvariantCulture, $"{e.Number} 1\n{sb.Length:D10} 00000 n \n");
            sb.Append(CultureInfo.InvariantCulture, $"{e.Number} 0 obj\n{e.Body}\nendobj\n");
        }
        var size = extra is { } x ? x.Number + 1 : bodies.Count + 1;
        var start = sb.Length;
        sb.Append(table).Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {size} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }

    /// <summary>A one-page file whose object stream (object 4) has this index and body, read through a cross-reference stream.</summary>
    private static byte[] PdfWithObjectStream(string index, string body, int firstNumber, int entries)
    {
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        string[] bodies =
        [
            Catalog, Pages, Page,
            $"<< /Type /ObjStm /N {entries} /First {index.Length} /Length {index.Length + body.Length} >>\nstream\n{index}{body}\nendstream",
        ];
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        var start = sb.Length;
        var rows = new StringBuilder("00 00000000 0000 ");
        foreach (var offset in offsets.Append(start))
            rows.Append(CultureInfo.InvariantCulture, $"01 {offset:X8} 0000 ");
        for (var i = 0; i < entries; i++)
            rows.Append(CultureInfo.InvariantCulture, $"02 00000004 {i:X4} ");
        rows.Append('>');
        sb.Append(CultureInfo.InvariantCulture,
            $"5 0 obj\n<< /Type /XRef /Size {firstNumber + entries} /Index [0 6 {firstNumber} {entries}] /W [1 4 2] /Root 1 0 R /Filter /ASCIIHexDecode /Length {rows.Length} >>\nstream\n{rows}\nendstream\nendobj\nstartxref\n{start}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(sb.ToString());
    }
}
