using System;
using System.IO;
using System.Linq;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.TestSupport;
using Excise.TestSupport.Content;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2242: excise's word breaks on the <see cref="WordGapFixtures"/> shapes,
/// judged against MuPDF and poppler reading the same bytes, never against
/// excise's own reading. Each reference is first checked against the fixture's
/// expected words, so a reference that changes fails here instead of turning
/// this into a gate that agrees with whatever it reads.
/// </summary>
[Trait("Kind", "Oracle")]
public class WordGapOracleTests
{
    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var f in WordGapFixtures.All) data.Add(f.Name);
        return data;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void PageText_Words_MatchMuPdfAndPoppler(string name)
    {
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool not installed [requires: tool:mutool]");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext not installed [requires: tool:pdftotext]");

        var fixture = WordGapFixtures.All.Single(f => f.Name == name);
        var bytes = fixture.Build();
        var path = Path.Combine(Path.GetTempPath(), $"excise-2242-{name}-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, bytes);
        try
        {
            var mutool = Words(MutoolTextExtractor.ExtractPage(path, 1));
            var poppler = Words(PdftotextTextExtractor.ExtractPage(path, 1));
            mutool.Should().Equal(fixture.Words, "fixture sanity: MuPDF reads these words");
            poppler.Should().Equal(fixture.Words, "fixture sanity: poppler reads these words");

            using var doc = PdfDocument.Open(bytes);
            Words(doc.GetPage(1).Text).Should().Equal(mutool, "excise must break words where MuPDF and poppler do");
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static string[] Words(string? text) =>
        (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
}
