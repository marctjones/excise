using System.IO;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Primitives;
using Excise.Core.Redaction;
using Excise.TestSupport;
using Xunit;

namespace Excise.Core.Tests.Fonts;

/// <summary>
/// #2167: a Type 1 font's name-keyed CFF program (<c>/FontFile3 /Type1C</c>)
/// built here from Technical Note #5176. A removed glyph leaves the charset,
/// the encoding, the CharStrings and, when its name is its own, the String INDEX.
/// </summary>
public sealed class CffNamedGlyphRemovalTests
{
    private const int SidA = 34, SidB = 35, SidC = 36, FirstCustomSid = 391;

    // 0 0 rmoveto, w hlineto, w vlineto, endchar: a different width per glyph tells them apart.
    private static byte[] Shape(int w) => [139, 139, 21, (byte)(139 + w), 6, (byte)(139 + w), 7, 14];

    private static readonly byte[] Notdef = [14];

    [Fact]
    public void RemovesTheGlyphItsNameAndItsCode_KeepsTheOthers()
    {
        var cff = Build([SidA, FirstCustomSid, SidC], [65, 66, 67], [Notdef, Shape(10), Shape(20), Shape(30)], "secretglyph", "keptstring");

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, new HashSet<int> { 2 }, new HashSet<int>(), out var refusal);

        refusal.Should().BeNull();
        edit!.RemovedNames.Should().Equal("secretglyph");
        var font = CffParser.Parse(edit.Data)!;
        font.GlyphNames.Should().Equal(".notdef", "A", "C");
        font.BuiltInEncodingNames![65].Should().Be("A");
        font.BuiltInEncodingNames[66].Should().BeNull();
        font.BuiltInEncodingNames[67].Should().Be("C");
        var bytes = Encoding.Latin1.GetString(edit.Data);
        bytes.Should().NotContain("secretglyph").And.Contain("keptstring");
        bytes.Should().NotContain(Encoding.Latin1.GetString(Shape(20)), "the removed outline is gone");
        bytes.Should().Contain(Encoding.Latin1.GetString(Shape(10))).And.Contain(Encoding.Latin1.GetString(Shape(30)));
    }

    [Theory]
    [InlineData(new[] { 1 }, new int[0], "A B C D")]          // C is drawn from A and B, so A stays with it
    [InlineData(new[] { 3 }, new int[0], "D")]                // nothing else uses them, so they go with C
    [InlineData(new[] { 3 }, new[] { 1 }, "A D")]             // A is still drawn by itself
    [InlineData(new[] { 1, 3, 4 }, new int[0], "")]
    public void AnAccentedGlyphKeepsWhatItIsDrawnFrom_AndTakesItAlong(int[] remove, int[] keep, string left)
    {
        // endchar with adx ady bchar achar (Technical Note #5177, appendix C).
        byte[] accented = [139, 139, 139 + 65, 139 + 66, 14];
        var cff = Build([SidA, SidB, SidC, SidC + 1], [65, 66, 67, 68], [Notdef, Shape(10), Shape(20), accented, Shape(40)]);

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, remove.ToHashSet(), keep.ToHashSet(), out var refusal);

        refusal.Should().BeNull();
        string.Join(' ', CffParser.Parse(edit?.Data ?? cff)!.GlyphNames.Skip(1)).Should().Be(left);
    }

    [Theory]
    [InlineData(new byte[] { 1, 1, 65, 2 }, new byte[] { 1, 2, 65, 0, 67, 0 })]                                   // one range, split
    [InlineData(new byte[] { 1, 2, 65, 1, 70, 0 }, new byte[] { 1, 2, 65, 0, 70, 0 })]
    [InlineData(new byte[] { 0x81, 1, 65, 2, 2, 90, 0, SidB, 91, 0, SidC }, new byte[] { 0x81, 2, 65, 0, 67, 0, 1, 91, 0, SidC })]
    [InlineData(new byte[] { 0x80, 3, 65, 66, 67, 1, 90, 0, SidB }, new byte[] { 0x80, 2, 65, 67, 0 })]
    public void EveryFormOfTheEncoding_LosesTheCodesOfTheRemovedGlyph(byte[] encoding, byte[] expected)
    {
        var cff = BuildWithEncoding([SidA, SidB, SidC], encoding, [Notdef, Shape(10), Shape(20), Shape(30)]);
        CffParser.Parse(cff)!.BuiltInEncodingNames!.Should().Contain("B", "control");

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, new HashSet<int> { 2 }, new HashSet<int>(), out var refusal);

        refusal.Should().BeNull();
        CffParser.Parse(edit!.Data)!.BuiltInEncodingNames!.Where(n => n != null).Distinct().Should().BeEquivalentTo("A", "C");
        edit.Data.AsSpan().IndexOf(expected).Should().BePositive();
    }

    [Fact]
    public void ASubroutineOnlyTheRemovedGlyphCalls_IsEmptiedWithIt()
    {
        // Global subr 0 draws a unique stroke; only glyph B calls it (bias 107).
        byte[] fragment = [139, 139, 21, 40, 6, 11];
        byte[] calls = [139, 139, 21, 32, 29, 14]; // rmoveto, callgsubr 0, endchar
        var cff = BuildWithGlobalSubrs([SidA, SidB, SidC], [65, 66, 67],
            [Notdef, Shape(10), calls, Shape(30)], [fragment]);

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, new HashSet<int> { 2 }, new HashSet<int>(), out var refusal);

        refusal.Should().BeNull();
        Encoding.Latin1.GetString(edit!.Data).Should().NotContain(Encoding.Latin1.GetString(fragment));
        CffParser.Parse(edit.Data)!.GlyphNames.Should().Equal(".notdef", "A", "C");
    }

    [Fact]
    public void AnOldHintThatDoesNothing_DoesNotStopTheRemoval()
    {
        byte[] dotted = [12, 0, .. Shape(10)];
        var cff = Build([SidA, SidB, SidC], [65, 66, 67], [Notdef, dotted, Shape(20), Shape(30)]);

        CffGlyphEditor.RemoveNamedGlyphs(cff, new HashSet<int> { 2 }, new HashSet<int>(), out var refusal).Should().NotBeNull(refusal);
    }

    [Fact]
    public void ASubroutineAKeptGlyphStillCalls_Stays()
    {
        byte[] fragment = [139, 139, 21, 41, 6, 11];
        byte[] calls = [139, 139, 21, 32, 29, 14];
        var cff = BuildWithGlobalSubrs([SidA, SidB, SidC], [65, 66, 67],
            [Notdef, calls, Shape(20), calls], [fragment]);

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, new HashSet<int> { 2 }, new HashSet<int>(), out var refusal);

        refusal.Should().BeNull();
        Encoding.Latin1.GetString(edit!.Data).Should().Contain(Encoding.Latin1.GetString(fragment));
        CffParser.Parse(edit.Data)!.GlyphNames.Should().Equal(".notdef", "A", "C");
    }

    [Fact]
    public void RedactingAWord_EmptiesASubroutineOnlyThatWordCalled()
    {
        byte[] fragment = [139, 139, 21, 42, 6, 11];
        byte[] calls = [139, 139, 21, 32, 29, 14];
        var cff = BuildWithGlobalSubrs([SidA, SidB, SidC], [65, 66, 67],
            [Notdef, Shape(10), calls, Shape(30)], [fragment]);
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(300, 200);
        var program = new PdfStream(cff);
        program.SetName("Subtype", "Type1C");
        var descriptor = new PdfDictionary();
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", "ABCDEF+Test");
        descriptor.SetInt("Flags", 32);
        descriptor.Set("CharSet", new PdfString(Encoding.ASCII.GetBytes("/A/B/C")));
        descriptor.Set("FontFile3", doc.AddIndirectObject(program));
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", "ABCDEF+Test");
        font.SetInt("FirstChar", 65);
        font.SetInt("LastChar", 67);
        font.Set("Widths", new PdfArray { 600, 600, 600 });
        font.Set("FontDescriptor", doc.AddIndirectObject(descriptor));
        var fonts = new PdfDictionary();
        fonts.Set("F1", doc.AddIndirectObject(font));
        var resources = new PdfDictionary();
        resources.Set("Font", fonts);
        page.Dictionary.Set("Resources", resources);
        page.Dictionary.Set("Contents", doc.AddIndirectObject(new PdfStream(
            Encoding.ASCII.GetBytes("BT /F1 12 Tf 20 150 Td (BB) Tj 0 -40 Td (AC) Tj ET"))));

        using var opened = PdfDocument.Open(doc.SaveToBytes());
        var report = opened.RedactText("BB", RedactionOptions.Default with { DrawBox = false });

        report.VerifiedRemovals.Should().Be(1);
        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal));
        using var saved = PdfDocument.Open(opened.SaveToBytes());
        var savedFont = saved.GetPage(1).GetFonts().Single().Font;
        var savedDescriptor = (PdfDictionary)saved.Resolve(savedFont.GetOptional("FontDescriptor")!);
        var savedProgram = (PdfStream)saved.Resolve(savedDescriptor.GetOptional("FontFile3")!);
        CffParser.Parse(savedProgram.DecodedData)!.GlyphNames.Should().Equal(".notdef", "A", "C");
        Encoding.Latin1.GetString(savedProgram.DecodedData).Should().NotContain(Encoding.Latin1.GetString(fragment));
    }

    [Fact]
    public void Rosewood_LosesAGlyphThatOnlyCallsASubroutine()
    {
        var source = TestRepoLayout.FindFile("test-pdfs", "pdfjs", "issue3694_reduced.pdf");
        Assert.SkipWhen(source == null, TestRepoLayout.AbsenceReason("test-pdfs/pdfjs/issue3694_reduced.pdf"));
        using var doc = PdfDocument.Open(File.ReadAllBytes(source!));
        var font = doc.GetPage(1).GetFonts().Single().Font;
        var descriptor = (PdfDictionary)doc.Resolve(font.GetOptional("FontDescriptor")!);
        var program = (PdfStream)doc.Resolve(descriptor.GetOptional("FontFile3")!);
        var cff = program.DecodedData;
        var names = CffParser.Parse(cff)!.GlyphNames;
        var remove = new HashSet<int>();
        for (var i = 0; i < names.Length; i++)
            if (names[i] is "G" or "m") remove.Add(i);
        remove.Should().HaveCount(2);
        CffGlyphEditor.OutlineGids(cff).Should().Contain(remove);

        var edit = CffGlyphEditor.RemoveNamedGlyphs(cff, remove, new HashSet<int>(), out var refusal);

        refusal.Should().BeNull();
        CffParser.Parse(edit!.Data)!.GlyphNames.Should().NotContain("G").And.NotContain("m")
            .And.Contain("K").And.Contain("a").And.Contain("p");
    }

    [Fact]
    public void RedactingAWord_EditsTheFontInsteadOfReportingIt()
    {
        var cff = Build([SidA, SidB, SidC], [65, 66, 67], [Notdef, Shape(10), Shape(20), Shape(30)]);
        using var doc = PdfDocument.CreateNew();
        var page = doc.Pages.AddBlank(300, 200);
        var program = new PdfStream(cff);
        program.SetName("Subtype", "Type1C");
        var descriptor = new PdfDictionary();
        descriptor.SetName("Type", "FontDescriptor");
        descriptor.SetName("FontName", "ABCDEF+Test");
        descriptor.SetInt("Flags", 32);
        descriptor.Set("CharSet", new PdfString(Encoding.ASCII.GetBytes("/A/B/C")));
        descriptor.Set("FontFile3", doc.AddIndirectObject(program));
        var font = new PdfDictionary();
        font.SetName("Type", "Font");
        font.SetName("Subtype", "Type1");
        font.SetName("BaseFont", "ABCDEF+Test");
        font.SetInt("FirstChar", 65);
        font.SetInt("LastChar", 67);
        font.Set("Widths", new PdfArray { 600, 600, 600 });
        font.Set("FontDescriptor", doc.AddIndirectObject(descriptor));
        var fonts = new PdfDictionary();
        fonts.Set("F1", doc.AddIndirectObject(font));
        var resources = new PdfDictionary();
        resources.Set("Font", fonts);
        page.Dictionary.Set("Resources", resources);
        page.Dictionary.Set("Contents", doc.AddIndirectObject(new PdfStream(
            Encoding.ASCII.GetBytes("BT /F1 12 Tf 20 150 Td (BB) Tj 0 -40 Td (AC) Tj ET"))));

        using var opened = PdfDocument.Open(doc.SaveToBytes());
        var report = opened.RedactText("BB", RedactionOptions.Default with { DrawBox = false });

        report.VerifiedRemovals.Should().Be(1);
        report.Carriers.Should().NotContain(c => c.Carrier.StartsWith("font ", StringComparison.Ordinal));
        using var saved = PdfDocument.Open(opened.SaveToBytes());
        var savedFont = saved.GetPage(1).GetFonts().Single().Font;
        var savedDescriptor = (PdfDictionary)saved.Resolve(savedFont.GetOptional("FontDescriptor")!);
        var savedProgram = (PdfStream)saved.Resolve(savedDescriptor.GetOptional("FontFile3")!);
        CffParser.Parse(savedProgram.DecodedData)!.GlyphNames.Should().Equal(".notdef", "A", "C");
        Encoding.ASCII.GetString(((PdfString)saved.Resolve(savedDescriptor.GetOptional("CharSet")!)).Bytes).Should().Be("/A/C");
    }

    // ---- a CFF writer ----------------------------------------------------------

    /// <summary>A program with a format 0 charset and encoding for glyphs 1.., and an empty Private DICT.</summary>
    private static byte[] Build(int[] sids, byte[] codes, byte[][] charStrings, params string[] strings) =>
        BuildWithEncoding(sids, [0, (byte)codes.Length, .. codes], charStrings, strings);

    private static byte[] BuildWithEncoding(int[] sids, byte[] encoding, byte[][] charStrings, params string[] strings)
    {
        byte[] header = [1, 0, 4, 1];
        var name = Index(Encoding.ASCII.GetBytes("ABCDEF+Test"));
        var stringIndex = Index(strings.Select(Encoding.ASCII.GetBytes).ToArray());
        byte[] globalSubrs = [0, 0];
        byte[] charset = [0, .. sids.SelectMany(s => new[] { (byte)(s >> 8), (byte)s })];
        var glyphs = Index(charStrings);

        byte[] Top(int charsetAt) => Index([
            .. Int(charsetAt), 15,
            .. Int(charsetAt + charset.Length), 16,
            .. Int(charsetAt + charset.Length + encoding.Length), 17,
            .. Int(0), .. Int(charsetAt + charset.Length + encoding.Length + glyphs.Length), 18]);
        var at = header.Length + name.Length + Top(0).Length + stringIndex.Length + globalSubrs.Length;
        return [.. header, .. name, .. Top(at), .. stringIndex, .. globalSubrs, .. charset, .. encoding, .. glyphs];

        static byte[] Int(int v) => [29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    }

    private static byte[] BuildWithGlobalSubrs(int[] sids, byte[] codes, byte[][] charStrings, byte[][] globalSubrs)
    {
        byte[] header = [1, 0, 4, 1];
        var name = Index(Encoding.ASCII.GetBytes("ABCDEF+Test"));
        byte[] stringIndex = [0, 0];
        var gsubrs = Index(globalSubrs);
        byte[] charset = [0, .. sids.SelectMany(s => new[] { (byte)(s >> 8), (byte)s })];
        byte[] encoding = [0, (byte)codes.Length, .. codes];
        var glyphs = Index(charStrings);

        byte[] Top(int charsetAt) => Index([
            .. Int(charsetAt), 15,
            .. Int(charsetAt + charset.Length), 16,
            .. Int(charsetAt + charset.Length + encoding.Length), 17,
            .. Int(0), .. Int(charsetAt + charset.Length + encoding.Length + glyphs.Length), 18]);
        var at = header.Length + name.Length + Top(0).Length + stringIndex.Length + gsubrs.Length;
        return [.. header, .. name, .. Top(at), .. stringIndex, .. gsubrs, .. charset, .. encoding, .. glyphs];

        static byte[] Int(int v) => [29, (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    }

    private static byte[] Index(params byte[][] items)
    {
        if (items.Length == 0) return [0, 0];
        var output = new List<byte> { (byte)(items.Length >> 8), (byte)items.Length, 1 };
        var offset = 1;
        output.Add((byte)offset);
        foreach (var item in items) output.Add((byte)(offset += item.Length));
        foreach (var item in items) output.AddRange(item);
        return output.ToArray();
    }
}
