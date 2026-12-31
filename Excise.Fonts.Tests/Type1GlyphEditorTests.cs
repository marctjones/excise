using System.Text;
using AwesomeAssertions;
using Xunit;

namespace Excise.Fonts.Tests;

/// <summary>
/// #2167: <see cref="Type1GlyphEditor"/> on Type 1 programs built here from
/// the Adobe Type 1 Font Format. The corpus cases (pdfTeX CMR10, a
/// <c>/lenIV 0</c> AvantGarde) are in Type1FontFileRedactionTests.
/// </summary>
public sealed class Type1GlyphEditorTests
{
    // Charstring operators (Type 1 Font Format §6.4).
    private static readonly byte[] Hsbw = [13], EndChar = [14], RLineTo = [5], ClosePath = [9], RMoveTo = [21],
        CallSubr = [10], Return = [11], HStem = [1], CallOtherSubr = [12, 16], Pop = [12, 17], Seac = [12, 6];

    /// <summary>Charstring numbers (§6.2): one byte for -107..107, two for up to ±1131.</summary>
    private static byte[] Num(params int[] values) => values.SelectMany(v => v switch
    {
        >= -107 and <= 107 => new[] { (byte)(v + 139) },
        >= 108 and <= 1131 => new[] { (byte)((v - 108) / 256 + 247), (byte)((v - 108) % 256) },
        >= -1131 and <= -108 => new[] { (byte)((-v - 108) / 256 + 251), (byte)((-v - 108) % 256) },
        _ => throw new ArgumentOutOfRangeException(nameof(values)),
    }).ToArray();
    private static byte[] Cs(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static readonly byte[] Square = Cs(Num(0, 500), Hsbw, Num(50, 0), RMoveTo, Num(100, 0), RLineTo, Num(0, 100), RLineTo, ClosePath, EndChar);
    private static readonly byte[] Blank = Cs(Num(0, 250), Hsbw, EndChar);

    [Fact]
    public void RemovesTheGlyphAndItsEncodingLine_KeepsEveryOtherByte()
    {
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["B"] = Square, ["C"] = Square });
        var edit = Remove(font, "B");

        Names(edit).Should().Equal(".notdef", "A", "C");
        edit.RemovedNames.Should().Equal("B");
        var clear = Encoding.Latin1.GetString(edit.Data, 0, edit.Length1);
        clear.Should().NotContain("/B put").And.Contain("dup 65 /A put").And.Contain("dup 67 /C put");
        Encoding.Latin1.GetString(font.Program, 0, font.Length1).Replace("dup 66 /B put\n", "").Should().Be(clear,
            "the cleartext loses the one encoding line and nothing else");
        Private(edit.Data, edit.Length1).Should().Be(Private(font.Program, font.Length1).Replace(Entry(font, "B"), ""),
            "the private section loses the one /CharStrings entry and nothing else");
        edit.Length3.Should().Be(font.Program.Length - font.Length1 - font.Length2, "the trailer is kept");
    }

    [Fact]
    public void NoLenIVEntry_CharStringsSkipTheDefaultFourBytes()
    {
        // Type 1 Font Format §5.7: lenIV defaults to 4. The four leading bytes
        // here read as operator 0, which no charstring may use: a reader that
        // assumed 0 could not read the font at all.
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square }, lenIV: null);
        var glyphs = Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out var refusal);
        refusal.Should().BeNull();
        glyphs!.Names.Should().Equal(".notdef", "A");
        glyphs.Outlines.Should().Equal(1);
    }

    [Fact]
    public void LenIVZero_CharStringsAreReadWithNoLeadingBytes()
    {
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["B"] = Square }, lenIV: 0);
        Names(Remove(font, "A")).Should().Equal(".notdef", "B");
    }

    [Fact]
    public void ASeacGlyph_TakesItsAccentWithIt_AndKeepsAKeptBase()
    {
        // Aacute = seac(A, acute): StandardEncoding 65 is A, 194 is acute.
        var aacute = Cs(Num(0, 500), Hsbw, Num(0, 0, 0, 65, 194), Seac);
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["acute"] = Square, ["Aacute"] = aacute, ["B"] = Square });
        var glyphs = Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out _)!;

        var edit = Type1GlyphEditor.RemoveGlyphs(font.Program, font.Length1, font.Length2,
            new HashSet<int> { glyphs.Names.ToList().IndexOf("Aacute") }, new HashSet<int> { glyphs.Names.ToList().IndexOf("A") },
            new HashSet<int> { 1, 2, 3, 4 }, out var refusal);

        refusal.Should().BeNull();
        Names(edit!).Should().Equal(".notdef", "A", "B");
        edit!.RemovedNames.Should().BeEquivalentTo(["Aacute", "acute"]);
    }

    [Fact]
    public void AHintSetOnlyRemovedGlyphsUse_IsEmptiedWithThem_TheDispatcherStays()
    {
        // Subr 4 is the standard hint-replacement dispatcher: it calls the
        // subroutine number the glyph pushed (here 5, hints only). Its stems
        // identify the glyph, so it goes with it; subrs 0-3 are fixed content.
        // No remaining glyph replaces hints here, so the dispatcher may go too.
        var subrs = StandardSubrs();
        subrs[5] = Cs(Num(0, 20), HStem, Return);
        var withHints = Cs(Num(0, 500), Hsbw, Num(5, 4), CallSubr, Num(50, 0), RMoveTo, Num(100, 0), RLineTo, ClosePath, EndChar);
        var font = Build(new() { [".notdef"] = Blank, ["A"] = withHints, ["B"] = Square }, subrs: subrs);

        var edit = Remove(font, "A");

        Names(edit).Should().Equal(".notdef", "B");
        edit.EmptiedSubrs.Should().Contain(5, "the hint set only A used");
        edit.EmptiedSubrs.Should().NotContain([0, 1, 2, 3], "the format fixes their content");
        var after = Private(edit.Data, edit.Length1);
        after.Should().NotContain(SubrEntry(font, 5));
        foreach (var fixedSubr in new[] { 0, 1, 2, 3 }.Where(subrs.ContainsKey))
            after.Should().Contain(SubrEntry(font, fixedSubr));
    }

    [Fact]
    public void AHintSetARemainingGlyphAlsoUses_Stays()
    {
        var subrs = StandardSubrs();
        subrs[5] = Cs(Num(0, 20), HStem, Return);
        var withHints = Cs(Num(0, 500), Hsbw, Num(5, 4), CallSubr, Num(50, 0), RMoveTo, Num(100, 0), RLineTo, ClosePath, EndChar);
        var font = Build(new() { [".notdef"] = Blank, ["A"] = withHints, ["B"] = withHints }, subrs: subrs);

        var edit = Remove(font, "A");

        edit.EmptiedSubrs.Should().BeEmpty();
        Private(edit.Data, edit.Length1).Should().Contain(SubrEntry(font, 5));
    }

    [Fact]
    public void ASubroutineOnlyRemovedGlyphsDraw_IsEmptiedWithThem()
    {
        var subrs = StandardSubrs();
        subrs[5] = Cs(Num(0, 100), RLineTo, Return);
        var withPath = Cs(Num(0, 500), Hsbw, Num(50, 0), RMoveTo, Num(100, 0), RLineTo, Num(5), CallSubr, ClosePath, EndChar);
        var font = Build(new() { [".notdef"] = Blank, ["A"] = withPath, ["B"] = Square }, subrs: subrs);

        var edit = Remove(font, "A");

        edit.EmptiedSubrs.Should().Equal(5);
        Names(edit).Should().Equal(".notdef", "B");
        var after = Private(edit.Data, edit.Length1);
        after.Should().NotContain(SubrEntry(font, 5), "the fragment is gone");
        foreach (var other in subrs.Keys.Where(k => k != 5))
            after.Should().Contain(SubrEntry(font, other), $"subroutine {other} is kept byte for byte");
    }

    [Fact]
    public void ASubroutineARemainingGlyphAlsoDraws_Stays()
    {
        var subrs = StandardSubrs();
        subrs[5] = Cs(Num(0, 100), RLineTo, Return);
        var withPath = Cs(Num(0, 500), Hsbw, Num(50, 0), RMoveTo, Num(100, 0), RLineTo, Num(5), CallSubr, ClosePath, EndChar);
        var font = Build(new() { [".notdef"] = Blank, ["A"] = withPath, ["B"] = withPath }, subrs: subrs);

        var edit = Remove(font, "A");

        edit.EmptiedSubrs.Should().BeEmpty("B still draws with subroutine 5");
        Private(edit.Data, edit.Length1).Should().Contain(SubrEntry(font, 5));
    }

    [Fact]
    public void AnUnknownOperator_IsRefused()
    {
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Cs(Num(0, 500), Hsbw, [2], EndChar) });
        Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out var refusal).Should().BeNull();
        refusal.Should().Contain("/A");
    }

    [Fact]
    public void OperatorFifteen_IsAPositionThatDrawsNothing()
    {
        // Old fonts (issue3207r's JansonText) put "0 0 15" in /space; FreeType
        // pops the operands and draws nothing.
        var font = Build(new() { [".notdef"] = Blank, ["space"] = Cs(Num(0, 250), Hsbw, Num(0, 0), [15], EndChar), ["A"] = Square });
        var glyphs = Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out var refusal);
        refusal.Should().BeNull();
        glyphs!.Outlines.Should().Equal(2);
    }

    [Fact]
    public void HexEncryptedSection_StaysHex()
    {
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["B"] = Square }, hex: true);
        var edit = Remove(font, "A");
        edit.Data.AsSpan(edit.Length1, edit.Length2).ToArray().Should().OnlyContain(b => Uri.IsHexDigit((char)b) || b == '\n');
        Names(edit).Should().Equal(".notdef", "B");
    }

    [Fact]
    public void LengthsThatMissTheTrailer_TheSectionEndsAfterItsClosefile()
    {
        // issue3928 writes /Length1 163312838540: the section ends where its
        // decrypted text says "closefile", before the zeros, as FreeType finds it.
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["B"] = Square });
        var all = new HashSet<int> { 0, 1, 2 };
        var right = Type1GlyphEditor.RemoveGlyphs(font.Program, font.Length1, font.Length2, new HashSet<int> { 1 }, new HashSet<int> { 0, 2 }, all, out var refusal);
        refusal.Should().BeNull();

        var wrong = Type1GlyphEditor.RemoveGlyphs(font.Program, font.Length1 - 1, int.MaxValue, new HashSet<int> { 1 }, new HashSet<int> { 0, 2 }, all, out refusal);

        // The bytes after "closefile" stay in the trailer, unread by any
        // interpreter; everything up to it is the same edit.
        refusal.Should().BeNull();
        wrong.Should().NotBeNull();
        Names(wrong!).Should().Equal(".notdef", "B");
        wrong!.Data.Length.Should().Be(right!.Data.Length);
        wrong.Length1.Should().Be(right.Length1);
        (wrong.Length2 + wrong.Length3).Should().Be(right.Length2 + right.Length3);
        Private(wrong.Data, wrong.Length1).Should().Be(Private(right.Data, right.Length1));
        wrong.Data.AsSpan(wrong.Length1 + wrong.Length2).EndsWith(font.Program.AsSpan(font.Length1 + font.Length2)).Should().BeTrue("the zeros and cleartomark are kept");
    }

    [Fact]
    public void LengthsThatMissTheTrailer_WithoutTheZeros_AreRefused()
    {
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square });
        byte[] shortTrailer = [.. font.Program[..(font.Length1 + font.Length2)], .. "\n0000\ncleartomark\n"u8.ToArray()];
        Type1GlyphEditor.ReadGlyphs(shortTrailer, font.Length1 - 1, font.Length2, out var refusal).Should().BeNull();
        refusal.Should().Contain("/Length1");
    }

    [Fact]
    public void AGlyphNamedWithTheEmptyName_IsAnEntryLikeAnyOther()
    {
        // bug1252420's Garamond,Italic has "/ 46 RD ..." among its CharStrings.
        var font = Build(new() { [".notdef"] = Blank, [""] = Square, ["A"] = Square });
        var glyphs = Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out var refusal);
        refusal.Should().BeNull();
        glyphs!.Names.Should().Equal(".notdef", "", "A");

        Names(Remove(font, "")).Should().Equal(".notdef", "A");
    }

    [Fact]
    public void APfbFramedProgram_StaysInPfbSegments()
    {
        // issue14462 stores its /FontFile as PFB. Its segment headers carry the lengths.
        var font = Build(new() { [".notdef"] = Blank, ["A"] = Square, ["B"] = Square });
        var clear = font.Program[..font.Length1];
        var encrypted = font.Program[font.Length1..(font.Length1 + font.Length2)];
        var trailer = font.Program[(font.Length1 + font.Length2)..];
        byte[] pfb = [.. Header(1, clear.Length), .. clear, .. Header(2, encrypted.Length), .. encrypted, .. Header(1, trailer.Length), .. trailer, 0x80, 0x03];

        var glyphs = Type1GlyphEditor.ReadGlyphs(pfb, null, null, out var refusal);
        refusal.Should().BeNull();
        var edit = Type1GlyphEditor.RemoveGlyphs(pfb, null, null, new HashSet<int> { 1 }, new HashSet<int> { 2 }, new HashSet<int> { 1, 2 }, out refusal);

        refusal.Should().BeNull();
        Names(edit!).Should().Equal(".notdef", "B");
        edit!.Data.AsSpan(0, 2).ToArray().Should().Equal(0x80, 0x01);
        BitConverter.ToInt32(edit.Data, 2).Should().Be(clear.Length - "dup 65 /A put\n".Length, "the ASCII segment's length is rewritten");
        var second = 6 + BitConverter.ToInt32(edit.Data, 2);
        edit.Data.AsSpan(second, 2).ToArray().Should().Equal(0x80, 0x02);
        edit.Data.AsSpan(second + 6 + BitConverter.ToInt32(edit.Data, second + 2)).ToArray()
            .Should().Equal([.. Header(1, trailer.Length), .. trailer, 0x80, 0x03], "the segments after the encrypted one are kept");

        static byte[] Header(int type, int length) => [0x80, (byte)type, .. BitConverter.GetBytes(length)];
    }

    // ---- building a program ----------------------------------------------------------

    /// <summary>The highest point, through lines, curves, subroutines, flex and an accent put on a letter.</summary>
    [Fact]
    public void TheHeightOfAGlyph_FollowsItsOutline()
    {
        byte[] vLineTo = [7], rrCurveTo = [8], hvCurveTo = [31], vhCurveTo = [30], div = [12, 12], seac = [12, 6];
        var flexPart = Cs(RMoveTo, Num(2), CallSubr);
        var font = Build(new()
        {
            [".notdef"] = Blank,
            ["A"] = Square,
            ["B"] = Cs(Num(0, 500), Hsbw, Num(10, -20), RMoveTo, Num(300), vLineTo, Num(1, 50, 2, -10, 3, -400), rrCurveTo, ClosePath, EndChar),
            ["C"] = Cs(Num(0, 500), Hsbw, Num(9, 9, 400, 50), hvCurveTo, Num(100, 9, 60, 9), vhCurveTo, EndChar),
            ["D"] = Cs(Num(0, 500), Hsbw, Num(0, 700), RMoveTo, Num(1), CallSubr, Num(50, 5), flexPart, Num(0, 0), flexPart,
                Num(0, 0), flexPart, Num(0, 6), flexPart, Num(0, -6), flexPart, Num(0, 0), flexPart, Num(50, -5), flexPart,
                Num(50, 100, 700, 0), CallSubr, EndChar),
            ["E"] = Cs(Num(0, 500), Hsbw, Num(0, 1001, 2), div, RMoveTo, Num(9), vLineTo, EndChar),
            ["acute"] = Cs(Num(0, 200), Hsbw, Num(0, 500), RMoveTo, Num(80), vLineTo, EndChar),
            ["Aacute"] = Cs(Num(0, 500), Hsbw, Num(0, 100, 150, 65, 194), seac),
        });

        var heights = Type1GlyphHeight.Read(font.Program, font.Length1, font.Length2)!;

        double?[] expected = [0, 0.1, 0.33, 0.61, 0.711, null, 0.58, 0.73, null];
        new[] { ".notdef", "A", "B", "C", "D", "E", "acute", "Aacute", "missing" }.Select(heights.Of).Should().Equal(expected);
    }

    private sealed record Font(byte[] Program, int Length1, int Length2, Dictionary<string, string> Entries, Dictionary<int, string> SubrEntries);

    private static Dictionary<int, byte[]> StandardSubrs() => new()
    {
        [0] = Cs(Num(3, 0), CallOtherSubr, Pop, Pop, [12, 33], Return),
        [1] = Cs(Num(0, 1), CallOtherSubr, Return),
        [2] = Cs(Num(0, 2), CallOtherSubr, Return),
        [3] = Cs(Return),
        [4] = Cs(Num(1, 3), CallOtherSubr, Pop, CallSubr, Return),
    };

    private static Font Build(Dictionary<string, byte[]> glyphs, int? lenIV = 4, Dictionary<int, byte[]>? subrs = null, bool hex = false)
    {
        var skip = lenIV ?? 4;
        byte[] Encrypt(byte[] cs) => Type1Eexec.Encrypt([.. new byte[skip], .. cs], Type1Eexec.CharStringSeed);

        var clear = new StringBuilder("%!PS-AdobeFont-1.0: Test 001.000\n/FontName /Test def\n/FontMatrix [0.001 0 0 0.001 0 0] readonly def\n/Encoding 256 array\n0 1 255 {1 index exch /.notdef put} for\n");
        foreach (var (name, code) in new[] { ("A", 65), ("B", 66), ("C", 67) })
            if (glyphs.ContainsKey(name)) clear.Append($"dup {code} /{name} put\n");
        clear.Append("readonly def\ncurrentdict end\ncurrentfile eexec\n");

        var priv = new MemoryStream();
        void W(string s) => priv.Write(Encoding.Latin1.GetBytes(s));
        W("dup /Private 8 dict dup begin\n/RD{string currentfile exch readstring pop}executeonly def\n/ND{noaccess def}executeonly def\n/NP{noaccess put}executeonly def\n");
        if (lenIV != null) W($"/lenIV {lenIV} def\n"); // null: no /lenIV entry at all
        subrs ??= StandardSubrs();
        var subrEntries = new Dictionary<int, string>();
        W($"/Subrs {subrs.Count} array\n");
        foreach (var (index, body) in subrs.OrderBy(s => s.Key))
        {
            var enc = Encrypt(body);
            var entry = new MemoryStream();
            entry.Write(Encoding.Latin1.GetBytes($"dup {index} {enc.Length} RD "));
            entry.Write(enc);
            entry.Write(" NP\n"u8);
            subrEntries[index] = Encoding.Latin1.GetString(entry.ToArray());
            priv.Write(entry.ToArray());
        }
        W("ND\n2 index /CharStrings " + glyphs.Count + " dict dup begin\n");
        var entries = new Dictionary<string, string>();
        foreach (var (name, body) in glyphs)
        {
            var enc = Encrypt(body);
            var entry = new MemoryStream();
            entry.Write(Encoding.Latin1.GetBytes($"/{name} {enc.Length} RD "));
            entry.Write(enc);
            entry.Write(" ND\n"u8);
            entries[name] = Encoding.Latin1.GetString(entry.ToArray());
            priv.Write(entry.ToArray());
        }
        W("end\nend\nreadonly put\nnoaccess put\ndup/FontName get exch definefont pop\nmark currentfile closefile\n");

        var encrypted = Type1Eexec.Encrypt([0, 0, 0, 0, .. priv.ToArray()], Type1Eexec.EexecSeed);
        var section = hex ? Type1Eexec.ToAsciiHex(encrypted) : encrypted;
        var trailer = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(new string('0', 64) + "\n", 8)) + "cleartomark\n");
        var clearBytes = Encoding.Latin1.GetBytes(clear.ToString());
        return new Font([.. clearBytes, .. section, .. trailer], clearBytes.Length, section.Length, entries, subrEntries);
    }

    private static string Entry(Font font, string name) => font.Entries[name];

    private static string SubrEntry(Font font, int index) => font.SubrEntries[index];

    private static Type1GlyphEditor.Edit Remove(Font font, string name)
    {
        var glyphs = Type1GlyphEditor.ReadGlyphs(font.Program, font.Length1, font.Length2, out var refusal);
        refusal.Should().BeNull();
        var index = glyphs!.Names.ToList().IndexOf(name);
        var all = Enumerable.Range(0, glyphs.Names.Count).ToHashSet();
        var edit = Type1GlyphEditor.RemoveGlyphs(font.Program, font.Length1, font.Length2, new HashSet<int> { index },
            all.Where(i => i != index).ToHashSet(), all, out refusal);
        refusal.Should().BeNull();
        edit.Should().NotBeNull();
        return edit!;
    }

    private static string Private(byte[] program, int length1)
    {
        var section = program.AsSpan(length1).ToArray();
        if (Type1Eexec.LooksLikeAsciiHex(program, length1)) section = Type1Eexec.ReadAsciiHex(program, length1, out _);
        return Encoding.Latin1.GetString(Type1Eexec.Decrypt(section, Type1Eexec.EexecSeed)).Split("mark currentfile closefile")[0];
    }

    private static IReadOnlyList<string> Names(Type1GlyphEditor.Edit edit)
    {
        var glyphs = Type1GlyphEditor.ReadGlyphs(edit.Data, edit.Length1, edit.Length2, out var refusal);
        refusal.Should().BeNull();
        return glyphs!.Names;
    }
}
