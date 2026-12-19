using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using System.Text;
using System.Threading.Tasks;
using Excise.Core.Document;
using Excise.Core.Fonts;
using Excise.Core.Text;
using Xunit;

namespace Excise.Core.Tests.Parsing;

/// <summary>
/// Regression inputs from coverage-guided fuzzing (Excise.Fuzz, #2117, #2121). Each test
/// names the target that found it and its issue. Inputs are libFuzzer-minimised bytes, or a
/// hand-built document of the same shape where the raw input was too large to inline.
/// </summary>
public class FuzzRegressionTests
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    /// <summary>
    /// parser target, #2298: an /Encrypt dictionary with no /P (819 bytes, minimised).
    /// Threw a raw KeyNotFoundException from PdfStandardSecurityHandler.Build.
    /// </summary>
    [Fact]
    public async Task EncryptWithoutPermissions_OpensOrRefusesWithTypedException()
    {
        var pdf = Convert.FromBase64String(
            "JVBERi0xLjcKJeLjz9MKMiAwIG9iaiAKPDwKL1BhZ2VzMDAwMCBuIAowMDAwMDAwNDYxIDAwMDAwIG4gCnRyYWlsZXIKCjw8" +
            "Ci9FbmNyeXB0IDYgMCBSCi9Sb290IDEgMCBSCi9TaXplIDcKL0lEIFs8ZGMyZWJjZjRhNGVhN2JmOWIxMDgwNGNhNjRhMTgx" +
            "NTI+PGUyNzcxZGZhNGRhOTJkODcyOGVlYjJmZTliPAovS2lkcyBbMyAwIFJdCi9UeXBlIC9QYWdlcwovQ291bnQgMQo+Pgpl" +
            "bmRvYmogCjMgMCBvYmogCjw8Ci9QYXJlbnQgMiAwIFIKL1Jlc291Rm9udAo+PgplbmRvYmogCjUgMCBvYmogCjwvRm9udEZp" +
            "bGUgNTMKPj4Kc3RyZWFtCmCz32DdKd/WdASK88nxuUqJj+zLu1s1rmlErXeAOC7EbvnrpjrAylM3S4iOaZ4/h4Q/KxQyCmVu" +
            "ZHN0cmVhbSAKZW5kb2JqIAo2IDAgb2JqIAo8PAovUiAzCi8xUCAtMzkwNAovTyAoutrR6GRCaZQnEW0+XVJxvICieBT8XoD4" +
            "Fe/u+Dk1TF8pCi9GaWx0ZXIgL1N0YW5kYXJkCi9MZW5ndGggMTI4Ci9WIDIKL1UgKLjxL4rD+ic9H9wwTpbIuw8AAAAAAAAA" +
            "AAAAAAAAAAAAKQo+PgplbmRvYmogeHJlZgowIDcKMDAwMDAwMDAwMCA2NTUzNSBmIAowMDAwMDAwMDE1IDAwMDAwIG4gCjAw" +
            "MDAwMDAwNjYgMDAwMDAgbiAKMDAwMDAwMDEyNSAwMDAwMCBuIAowMDAwMDAwMjU0IDAwMDAwIG4gCjAwMDAwMDAzNTUgMDAw" +
            "MDAgbiAKMDAwMDAwMDQ2MSAwMDAwMCBuIAp0cmFpbGVyCgo8PAovRW5jcnlwdCA2IDAgUgovUm9vdCAxIDAgUgovU2l6ZSA3" +
            "Ci9JRCBbPGRjMmViY2Y0YTRlYTdiZjliMTA4MDRjYTY0YTE4MTUyPjxlMjc3MWRmYTRkYTkyZDg3MjhlZWIyZmU5YmUxMWRl" +
            "Mz5dCj4+CnN0YXJ0eHJlZgo2MDgKJSVFT0YK");

        await AdversarialInputContract.WithinBudget("#2298", Budget, () =>
        {
            try
            {
                using var doc = PdfDocument.Open(pdf);
                _ = doc.PageCount;
            }
            catch (Exception ex)
            {
                AdversarialInputContract.AssertGraceful(ex, "#2298 missing /P", pdf);
            }
        });
    }

    /// <summary>
    /// text target, #2299: a simple font whose /Widths entry for the shown code is a name.
    /// ContentStreamWalker.GetCharWidth threw a raw InvalidCastException. A non-numeric entry
    /// now gets /MissingWidth (§9.2.4), and an indirect-reference entry, which is legal,
    /// is resolved.
    /// </summary>
    [Fact]
    public async Task WidthsEntryNotANumber_AdvancesByMissingWidth()
    {
        // A: /NotANumber -> /MissingWidth 250. B: 7 0 R -> 500. C: 600 (control). 12 pt.
        var pdf = OnePageDocument(
            "BT /F1 12 Tf 72 720 Td (ABC) Tj ET",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /FirstChar 65 /LastChar 67 " +
                "/Widths [/NotANumber 7 0 R 600] /FontDescriptor 6 0 R >>",
            "<< /Type /FontDescriptor /FontName /Helvetica /Flags 32 /MissingWidth 250 >>",
            "500");

        IReadOnlyList<Excise.Core.Graphics.Letter>? letters = null;
        await AdversarialInputContract.WithinBudget("#2299", Budget, () =>
        {
            using var doc = PdfDocument.Open(pdf);
            letters = new TextExtractor(doc.GetPage(1)).ExtractLetters();
        });

        var shown = letters!;
        shown.Select(l => l.Value).Should().Equal("A", "B", "C");
        (shown[1].StartX - shown[0].StartX).Should().BeApproximately(250 / 1000.0 * 12, 1e-6);
        (shown[2].StartX - shown[1].StartX).Should().BeApproximately(500 / 1000.0 * 12, 1e-6);
    }

    /// <summary>
    /// text target, #2300: an embedded encoding CMap whose many wide cidranges each expanded
    /// up to the per-range cap, with no cap on the total. The fuzz input (libharu's
    /// Modern-UTF8-H with one byte changed) cost 3.6 to 8 s per parse. Past
    /// <see cref="CidCMap"/>'s total budget the CMap is refused, never truncated, and the
    /// caller treats it as unreadable (#659). Here: 1,000 copies of the widest range the
    /// per-range cap allows, about 65 million writes before the fix.
    /// The refusal is the check. The time budget only bounds the unfixed case: refusing still
    /// costs the ~1 million writes under the budget, 0.6 to 1 s in Debug alone and over 2 s
    /// in the loaded push gate, while the unfixed parse takes about 40 s.
    /// </summary>
    [Fact]
    public async Task CMapWithManyWideRanges_IsRefusedWithinBudget()
    {
        var bytes = CMapWithFullTwoByteRanges(1000);

        await AdversarialInputContract.WithinBudget("#2300", TimeSpan.FromSeconds(15), () =>
        {
            var act = () => CidCMap.Parse(bytes);
            act.Should().Throw<Excise.Core.Parsing.PdfParseException>().WithMessage("*#2300*");
        });
    }

    /// <summary>
    /// The #2300 budget is 16 full 2-byte ranges: a CMap at exactly the budget still parses,
    /// one range more is refused. Real CMaps are far below it (the largest predefined one
    /// expands to about 29,000 codes; libharu's UTF-8 and UTF-16 CMaps to about 65,000).
    /// </summary>
    [Fact]
    public void CMapBudget_AllowsSixteenFullRanges_RefusesSeventeen()
    {
        CidCMap.Parse(CMapWithFullTwoByteRanges(16)).Mapping.Should().HaveCount(65536);

        var act = () => CidCMap.Parse(CMapWithFullTwoByteRanges(17));
        act.Should().Throw<Excise.Core.Parsing.PdfParseException>();
    }

    private static byte[] CMapWithFullTwoByteRanges(int ranges)
    {
        var cmap = new StringBuilder("/CIDInit /ProcSet findresource begin 12 dict begin begincmap\n")
            .Append("1 begincodespacerange <0000> <FFFF> endcodespacerange\n");
        for (int done = 0; done < ranges; done += 100)
        {
            int block = Math.Min(100, ranges - done);
            cmap.Append(System.Globalization.CultureInfo.InvariantCulture, $"{block} begincidrange\n");
            for (int i = 0; i < block; i++) cmap.Append("<0000> <FFFF> 0\n");
            cmap.Append("endcidrange\n");
        }
        cmap.Append("endcmap end end\n");
        return Encoding.ASCII.GetBytes(cmap.ToString());
    }

    /// <summary>Objects 1-5 are catalog, pages, page, content and font; <paramref name="more"/> follow from 6.</summary>
    private static byte[] OnePageDocument(string content, string font, params string[] more)
    {
        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            font,
        }.Concat(more).ToArray();
        var sb = new StringBuilder("%PDF-1.7\n");
        var offsets = new long[bodies.Length + 1];
        for (int i = 0; i < bodies.Length; i++)
        {
            offsets[i + 1] = sb.Length;
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }
        long xref = sb.Length;
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1))
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
