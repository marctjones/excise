using System.Text;
using AwesomeAssertions;
using Excise.Core.Fonts;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Text;

public class CidCMapParserTests
{
    [Fact]
    public void Parse_BfCharType0EncodingMap_DecodesCharacterCodesToCids()
    {
        var cmapData = Encoding.UTF8.GetBytes("""
            /CIDInit /ProcSet findresource begin
            12 dict begin
            begincmap
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            3 beginbfchar
            <0020> <0003>
            <0043> <0026>
            <0068> <004b>
            endbfchar
            endcmap
            end
            end
            """);

        var cmap = CidCMap.Parse(cmapData);

        cmap.Mapping[(0x0020, 2)].Should().Be(0x0003);
        cmap.Mapping[(0x0043, 2)].Should().Be(0x0026);
        cmap.Mapping[(0x0068, 2)].Should().Be(0x004b);
        cmap.Decode([0x00, 0x43, 0x00, 0x68, 0x00, 0x20])
            .Should().Equal(0x0026, 0x004b, 0x0003);
    }

    [Fact]
    public void Parse_CidRangeAndBfRange_DecodesIncrementingAndArrayRanges()
    {
        var cmap = CidCMap.Parse("""
            2 begincodespacerange
            <00> <7f>
            <8100> <81ff>
            endcodespacerange
            1 begincidrange
            <41> <43> 100
            endcidrange
            1 beginbfrange
            <8101> <8103> [<0200> <0205> <0209>]
            endbfrange
            """);

        cmap.Decode([0x41, 0x42, 0x43, 0x81, 0x01, 0x81, 0x02, 0x81, 0x03])
            .Should().Equal(100, 101, 102, 0x0200, 0x0205, 0x0209);
    }

    [Fact]
    public void Parse_UseCMapIdentityH_InheritsTwoByteCodespace()
    {
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <20> <7f>
            endcodespacerange
            /Identity-H usecmap
            """);

        cmap.CodespaceRanges.Should().Contain(r => r.Low == 0 && r.High == 0xffff && r.Bytes == 2);
        cmap.Decode([0x00, 0x41, 0x00, 0x42])
            .Should().Equal(0x0041, 0x0042);
    }

    // The tests below pin the parser/decoder edge branches that previously
    // ran only under corpus fixtures (which CI does not download) — added
    // while closing the CI coverage-gate shortfall for v2.30.0, but each
    // asserts real spec behavior, not just line execution.

    [Fact]
    public void Parse_CidCharAndDecimalDestinations_MapIndividualCodes()
    {
        // begincidchar (not bfchar) with a DECIMAL destination — both the
        // cidchar keyword branch and TryGetCid's Number branch.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            2 begincidchar
            <0041> 7
            <0042> <000A>
            endcidchar
            """);

        cmap.Mapping[(0x0041, 2)].Should().Be(7);
        cmap.Mapping[(0x0042, 2)].Should().Be(10);
    }

    [Fact]
    public void Decode_EmptyInput_ReturnsEmpty()
    {
        CidCMap.Parse("1 begincidchar <41> 1 endcidchar").Decode([]).Should().BeEmpty();
    }

    [Fact]
    public void Decode_NoCodespacesDeclared_DecodesTwoBytesAndUnmappedCodesAreCidZero()
    {
        // A CMap with mappings but no begincodespacerange is malformed and the
        // spec defines no default codespace; excise keeps decoding 2 bytes at a
        // time so its 2-byte mappings stay reachable. An unmapped code is CID 0
        // (§9.7.6.3), not its own value. #2181
        var cmap = CidCMap.Parse("1 begincidchar <0041> 900 endcidchar");
        cmap.DecodeDetailed([0x00, 0x41, 0x00, 0x99]).Should().Equal((0x0041, 900, 2), (0x0099, 0, 2));
    }

    [Fact]
    public void Decode_ByteOutsideEveryCodespace_IsAOneByteInvalidCode()
    {
        // 0xFF is outside the only codespace <00> <7f>: an invalid code of
        // one byte (see Decode_InvalidCode_TakesTheLengthOfTheBestPartialMatch),
        // with no character mapping, so CID 0. The decoder must not pair it
        // with the following byte, and must not loop or drop input.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <00> <7f>
            endcodespacerange
            1 begincidrange
            <00> <7f> 0
            endcidrange
            """);

        cmap.DecodeDetailed([0x41, 0xFF, 0x41]).Should().Equal((0x41, 0x41, 1), (0xFF, 0, 1), (0x41, 0x41, 1));
        cmap.DecodeDetailed([0xFF]).Should().Equal((0xFF, 0, 1));
    }

    [Fact]
    public void Parse_CommentsAndStringLiterals_AreSkippedByTheTokenizer()
    {
        // % comments and (...) string literals (with nesting and escapes)
        // appear in real CMap prologues; the tokenizer must skip both
        // without corrupting subsequent tokens.
        var cmap = CidCMap.Parse("""
            %%BeginResource: CMap (Custom)
            /Notice (a (nested) literal with \) an escaped paren) def
            1 begincodespacerange
            <00> <ff>
            endcodespacerange
            1 begincidchar
            <41> 5
            endcidchar
            """);

        cmap.Mapping[(0x41, 1)].Should().Be(5);
        cmap.Decode([0x41]).Should().Equal(5);
    }

    [Fact]
    public void Parse_MalformedSections_StopParsingThatSectionButKeepTheRest()
    {
        // A cidrange whose destination is garbage (a Name, not hex/number)
        // must abort that section without throwing and without poisoning a
        // later, well-formed section.
        var cmap = CidCMap.Parse("""
            1 begincidrange
            <41> <43> /NotACid
            endcidrange
            1 begincidchar
            <50> 77
            endcidchar
            """);

        cmap.Mapping.Should().NotContainKey((0x41, 1));
        cmap.Mapping[(0x50, 1)].Should().Be(77);
    }

    [Fact]
    public void Parse_DescendingRange_IsIgnoredRatherThanLooping()
    {
        var cmap = CidCMap.Parse("""
            1 begincidrange
            <43> <41> 100
            endcidrange
            """);

        cmap.Mapping.Should().BeEmpty("high < low is a malformed range, not an infinite loop");
    }

    [Fact]
    public void Parse_BfRangeArrayShorterThanRange_MapsOnlyProvidedEntries()
    {
        var cmap = CidCMap.Parse("""
            1 beginbfrange
            <41> <45> [<0100> <0101>]
            endbfrange
            """);

        cmap.Mapping[(0x41, 1)].Should().Be(0x0100);
        cmap.Mapping[(0x42, 1)].Should().Be(0x0101);
        cmap.Mapping.Should().NotContainKey((0x43, 1), "the array ran out — no invented mappings");
    }

    [Fact]
    public void Parse_OddLengthHexAndNegativeNumbers_AreTolerated()
    {
        // Odd-length hex gets an implied leading zero (spec-tolerant), and a
        // negative decimal destination parses via the number token path.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <0> <f>
            endcodespacerange
            1 begincidchar
            <A> -1
            endcidchar
            """);

        cmap.Mapping[(0x0A, 1)].Should().Be(-1);
    }

    [Fact]
    public void Parse_UseCMapUnknownName_DoesNotAddCodespaces()
    {
        var cmap = CidCMap.Parse("/SomeUnknown-CMap usecmap");
        cmap.CodespaceRanges.Should().BeEmpty(
            "only the Identity CMaps are predefined; unknown usecmap names contribute nothing");
    }

    [Fact]
    public void Parse_TruncatedSections_DoNotThrow()
    {
        // Sections cut off mid-pair/mid-triple (real-world truncated
        // streams) must parse to whatever was complete, without exceptions.
        var truncatedPairs = CidCMap.Parse("2 begincidchar <41> 1 <42>");
        truncatedPairs.Mapping[(0x41, 1)].Should().Be(1);
        truncatedPairs.Mapping.Should().NotContainKey((0x42, 1));

        var truncatedTriple = CidCMap.Parse("1 begincidrange <41> <43>");
        truncatedTriple.Mapping.Should().BeEmpty();

        var truncatedCodespace = CidCMap.Parse("1 begincodespacerange <00>");
        truncatedCodespace.CodespaceRanges.Should().BeEmpty();
    }

    // ── #515 slice 4: per-byte-range codespace matching (§9.7.6.2) ──────────
    //
    // Expected sequences below are computed from the CMap spec by hand, not
    // from excise: a codespace <lo> <hi> contains a code only when EVERY byte
    // lies within the corresponding byte range of the bounds — NOT when the
    // code's scalar value lies within [lo, hi].

    [Fact]
    public void Decode_CodespaceMatchIsByteWise_NotScalar()
    {
        // 90ms-RKSJ-shaped: 1-byte <00> <80>, 2-byte <8140> <FEFE>. The
        // cidrange covers <81FF> SCALAR-wise, but <81FF> is not in the
        // codespace byte-wise (0xFF is outside the trailing-byte range
        // [0x40, 0xFE]), so it is an invalid code: CID 0, not 100 + 0xBF.
        var cmap = CidCMap.Parse("""
            2 begincodespacerange
            <00> <80>
            <8140> <FEFE>
            endcodespacerange
            1 begincidchar
            <41> 7
            endcidchar
            1 begincidrange
            <8140> <81FF> 100
            endcidrange
            """);

        // <8141>: byte 0 ∈ [81,FE], byte 1 ∈ [40,FE] → one valid 2-byte code.
        cmap.DecodeDetailed([0x81, 0x41]).Should().Equal((0x8141, 101, 2));

        // <81FF>: the lead byte partially matches the 2-byte range, so the
        // invalid code is 2 bytes long (§9.7.6.3 (b)) and maps to CID 0.
        cmap.DecodeDetailed([0x81, 0xFF]).Should().Equal((0x81FF, 0, 2));

        // A mixed stream around the invalid pair keeps byte-exact segmentation.
        cmap.DecodeDetailed([0x81, 0x41, 0x81, 0xFF, 0x41, 0x81, 0x49])
            .Should().Equal((0x8141, 101, 2), (0x81FF, 0, 2), (0x41, 7, 1), (0x8149, 109, 2));
    }

    [Fact]
    public void Decode_InvalidCode_TakesTheLengthOfTheBestPartialMatch()
    {
        // Only a 2-byte codespace. §9.7.6.3 (b): an invalid code whose LEAD
        // byte the range claims consumes the range's width. A lead byte no
        // range claims consumes ONE byte, as mutool, pdftotext and Ghostscript
        // do; §9.7.6.3 (a) would take the shortest code length (2 here) and
        // swallow the next code's lead. Invalid codes map to CID 0.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <8140> <FEFE>
            endcodespacerange
            1 begincidrange
            <8140> <8150> 1
            endcidrange
            """);

        cmap.DecodeDetailed([0x81, 0xFF, 0x81, 0x41])
            .Should().Equal((0x81FF, 0, 2), (0x8141, 2, 2));
        cmap.DecodeDetailed([0xFF, 0x81, 0x41, 0x81, 0x42])
            .Should().Equal((0xFF, 0, 1), (0x8141, 2, 2), (0x8142, 3, 2));
    }

    [Fact]
    public void Decode_InvalidCode_LongestPartialMatchWins_TiesGoToShorterCodes()
    {
        // §9.7.6.3 (b), by hand:
        //   <81 41 FF>: the 2-byte range <8240> <82FE> matches 0 leading bytes,
        //   the 3-byte range <814000> <81FEFE> matches 2 → a 3-byte invalid code.
        //   <81 20 ..>: with <8140> <81FE> and <814000> <81FEFE> both matching
        //   exactly 1 leading byte, the tie goes to the shorter codes → 2 bytes.
        var longest = CidCMap.Parse("""
            2 begincodespacerange
            <8240> <82FE>
            <814000> <81FEFE>
            endcodespacerange
            """);
        longest.DecodeDetailed([0x81, 0x41, 0xFF]).Should().Equal((0x8141FF, 0, 3));

        var tie = CidCMap.Parse("""
            2 begincodespacerange
            <8140> <81FE>
            <814000> <81FEFE>
            endcodespacerange
            """);
        tie.DecodeDetailed([0x81, 0x20, 0x81, 0x41]).Should().Equal((0x8120, 0, 2), (0x8141, 0, 2));
    }

    [Fact]
    public void Decode_TruncatedTrailingCode_ConsumesRemainingByte()
    {
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <8140> <FEFE>
            endcodespacerange
            1 begincidrange
            <8140> <8150> 1
            endcidrange
            """);

        // A dangling lead byte at end-of-input cannot form a 2-byte code;
        // it is consumed as what is left (1 byte), not dropped, and is CID 0.
        cmap.DecodeDetailed([0x81, 0x41, 0x81])
            .Should().Equal((0x8141, 2, 2), (0x81, 0, 1));
    }

    [Fact]
    public void Decode_RealRksjCMap_RejectsByteWiseInvalidTrailByte()
    {
        // The shipped 90ms-RKSJ-H declares <8140> <9FFC> / <E040> <FCFC>
        // 2-byte spaces. <81FF> is scalar-inside [0x8140, 0x9FFC] but its
        // trail byte 0xFF exceeds 0xFC — per-byte matching must treat it as
        // an invalid code (2 bytes via the lead), NOT as a valid member
        // eligible for cidrange mapping.
        var cmap = PredefinedCMapProvider.TryGetEncodingCMap("90ms-RKSJ-H");
        cmap.Should().NotBeNull();

        var decoded = cmap!.DecodeDetailed([0x81, 0xFF, 0x41]);
        decoded.Should().HaveCount(2);
        decoded[0].ByteLength.Should().Be(2, "the lead byte 0x81 claims the 2-byte width");
        decoded[0].Code.Should().Be(0x81FF);
        decoded[1].Should().Be((0x41, 264, 1), "the following ASCII byte decodes normally");
    }

    // ── #515 slice 4: malformed-CMap resilience ─────────────────────────────

    [Fact(Timeout = 30000)]
    public void Parse_HugeCidRange_IsCappedWithoutHangingOrExhaustingMemory()
    {
        // A hostile range spanning the whole positive int space: a naive
        // scalar expansion would insert 2^31 entries (OOM) — and with
        // <FFFFFFFF> as the bound an int loop counter would wrap and never
        // terminate. The parser must cap the expansion and keep working.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <00000000> <FFFFFFFF>
            endcodespacerange
            1 begincidrange
            <00000000> <7FFFFFFF> 5
            endcidrange
            """);

        cmap.Mapping.Count.Should().BeLessThanOrEqualTo(65536);
        cmap.Mapping[(0, 4)].Should().Be(5);
        cmap.Mapping[(0xFFFF, 4)].Should().Be(5 + 0xFFFF, "the cap keeps a full 64K prefix intact");
    }

    [Fact(Timeout = 30000)]
    public void Parse_FullTwoByteRange_SurvivesTheCapIntact()
    {
        // The largest legitimate incrementing range must not be truncated.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            1 begincidrange
            <0000> <FFFF> 0
            endcidrange
            """);

        cmap.Mapping.Count.Should().Be(65536);
        cmap.Mapping[(0xFFFF, 2)].Should().Be(0xFFFF);
    }

    [Fact(Timeout = 30000)]
    public void Parse_JunkContent_DoesNotThrowOrHang()
    {
        // Assorted garbage: binary noise, over-long hex bounds, dangling
        // delimiters, an unterminated string literal. Graceful no-crash
        // parsing is all that is required.
        var junk = new[]
        {
            "\u0000\u0001\u0002<<<<>>>>[[[]]]",
            "1 begincodespacerange <112233445566778899AABB> <FFFFFFFFFFFFFFFFFFFFFF> endcodespacerange",
            "1 begincidrange <41> <40> 7 endcidrange",   // hi < lo
            "begincmap endcmap (unterminated literal",
            "/ /// %%% < > <zz> begincidchar",
            "1 beginbfrange <0000> <FFFFFFFF> <0041> endbfrange",
        };

        foreach (var content in junk)
        {
            var cmap = CidCMap.Parse(content);
            // Decoding arbitrary bytes over whatever survived must also work.
            cmap.Decode([0x41, 0xFF, 0x00]).Should().NotBeNull();
        }
    }

    // ── #2181: §9.7.6.2–9.7.6.3 lookup rules ────────────────────────────────
    //
    // Expected CIDs are worked out from ISO 32000-2 by hand. Each fixture
    // leaves out the operator whose default it pins.

    [Fact]
    public void Decode_MappingsAreKeyedByCodeLength()
    {
        // §9.7.6.2: a code "shall be looked up in the character code mappings
        // for codes of that length". The 1-byte code <29> and the 2-byte
        // mapping <0029> are different codes.
        var cmap = CidCMap.Parse("""
            2 begincodespacerange
            <00> <7F>
            <8000> <FFFF>
            endcodespacerange
            2 begincidchar
            <29> 7
            <0029> 41
            endcidchar
            """);
        cmap.DecodeDetailed([0x29]).Should().Equal((0x29, 7, 1));

        var twoByteMappingOnly = CidCMap.Parse("""
            2 begincodespacerange
            <00> <7F>
            <8000> <FFFF>
            endcodespacerange
            1 begincidchar
            <0029> 41
            endcidchar
            """);
        // No 1-byte mapping and no notdef mapping: CID 0, not the 2-byte <0029>'s CID 41.
        twoByteMappingOnly.DecodeDetailed([0x29]).Should().Equal((0x29, 0, 1));
    }

    [Fact]
    public void Decode_OneByteCodeUnderTwoByteCodespace_IsCidZero()
    {
        // The #2181 probe: a 1-byte string <29> under a 2-byte-only CMap is an
        // invalid code cut short by the end of the string. It must not reach
        // the 2-byte cidrange that covers <0029> (CID 41, 'H' in Japan1).
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <0000> <FFFF>
            endcodespacerange
            1 begincidrange
            <0020> <007E> 1
            endcidrange
            """);
        cmap.DecodeDetailed([0x29]).Should().Equal((0x29, 0, 1));
        cmap.DecodeDetailed([0x00, 0x29]).Should().Equal((0x0029, 10, 2));
    }

    [Fact]
    public void Decode_UnmappedCodeWithoutNotdefMapping_IsCidZero()
    {
        // §9.7.6.3: "If the CMap does not contain either a character mapping
        // or a notdef mapping for the code ... the glyph for CID 0 shall be
        // substituted." No notdef block here.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <00> <FF>
            endcodespacerange
            1 begincidrange
            <41> <5A> 34
            endcidrange
            """);
        cmap.Decode([0x41, 0x61, 0x5A]).Should().Equal(34, 0, 59);
    }

    [Fact]
    public void Decode_NotdefCharAndNotdefRange_MapUnmappedCodes()
    {
        // §9.7.6.3: unmapped codes take their notdef mapping. Every code of a
        // notdefrange maps to the SAME CID (it does not increment), a notdef
        // mapping never overrides a character mapping, and notdef mappings
        // are keyed by code length like character mappings.
        var cmap = CidCMap.Parse("""
            2 begincodespacerange
            <00> <7F>
            <8000> <FFFF>
            endcodespacerange
            1 begincidrange
            <41> <5A> 34
            endcidrange
            2 beginnotdefrange
            <00> <1F> 1
            <40> <42> 3
            endnotdefrange
            2 beginnotdefchar
            <7F> 2
            <0005> 9
            endnotdefchar
            """);

        cmap.DecodeDetailed([0x05, 0x1F, 0x7F, 0x41, 0x60, 0x80, 0x05])
            .Should().Equal((0x05, 1, 1), (0x1F, 1, 1), (0x7F, 2, 1), (0x41, 34, 1), (0x60, 0, 1), (0x8005, 0, 2));
        cmap.NotdefRanges.Should().HaveCount(4);
    }

    [Fact]
    public void Decode_InvalidCode_TakesItsNotdefMapping()
    {
        // §9.7.6.3: for an invalid code "a substitute glyph is chosen as just
        // described" — the notdef mappings, then CID 0.
        var cmap = CidCMap.Parse("""
            1 begincodespacerange
            <8140> <FEFE>
            endcodespacerange
            1 beginnotdefrange
            <8100> <81FF> 5
            endnotdefrange
            """);
        cmap.DecodeDetailed([0x81, 0xFF, 0x82, 0xFF]).Should().Equal((0x81FF, 5, 2), (0x82FF, 0, 2));
    }

    [Fact]
    public void Decode_OverlappingCodespaces_MatchShortestFirst()
    {
        // §9.7.6.2 matches the first byte against the 1-byte ranges before
        // reading a second byte. Overlapping ranges are malformed ("shall not
        // overlap"), but producers write <00> <FF> beside <0000> <FFFF>: the
        // 1-byte range claims every byte. mutool reads it so; pdftotext and
        // Ghostscript let the 2-byte range win, in either declaration order.
        var cmap = CidCMap.Parse("""
            2 begincodespacerange
            <0000> <FFFF>
            <00> <FF>
            endcodespacerange
            1 begincidrange
            <00> <FF> 0
            endcidrange
            """);
        cmap.DecodeDetailed([0x00, 0x41]).Should().Equal((0x00, 0, 1), (0x41, 0x41, 1));
    }

    [Fact]
    public void Parse_NoWModeEntry_IsHorizontal()
    {
        // §9.7.5.3 Table 120: WMode "Default value: 0".
        CidCMap.Parse("""
            1 begincodespacerange
            <00> <FF>
            endcodespacerange
            """).WMode.Should().Be(0);
    }

    [Fact]
    public void Parse_UseCMap_InheritsTheNotdefMappingsOfTheBase()
    {
        // 90ms-RKSJ-H declares `<00> <1f> 231` as a notdefrange; an embedded
        // CMap built on it with usecmap inherits it, and its own entries win.
        var cmap = CidCMap.Parse("""
            /90ms-RKSJ-H usecmap
            1 begincidchar
            <41> 5
            endcidchar
            """, static name => PredefinedCMapProvider.TryGetEncodingCMap(name));

        cmap.DecodeDetailed([0x05, 0x41, 0x42])
            .Should().Equal((0x05, 231, 1), (0x41, 5, 1), (0x42, 265, 1));
    }

    [Fact]
    public void Parse_UseCMapIdentityH_MapsEveryTwoByteCodeToItsOwnCid_OwnEntriesWin()
    {
        // Identity-H maps each 2-byte code to the CID of equal value; a CMap
        // that uses it overrides only the codes it lists.
        var cmap = CidCMap.Parse("""
            /Identity-H usecmap
            1 begincidchar
            <0041> 900
            endcidchar
            """);
        cmap.Decode([0x00, 0x41, 0x12, 0x34]).Should().Equal(900, 0x1234);
    }
}
