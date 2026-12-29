using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// The glyph-level redaction pipeline is intact (#49, CLAUDE.md "Redaction is security-critical"): the document and
/// GUI entry points still delegate to the glyph-level engine, its stages exist, and nothing has been simplified into a
/// visual-only black box, which leaves the text extractable.
///
/// <para>Call patterns are matched against CODE only (comments stripped). A prose mention of the construct satisfies a
/// naive search: #941 measured both downgrades this guards against, a visual-only box in place of the document-level
/// delegation and in place of the GUI's call, passing because of doc comments that named RedactArea. Stripping only
/// removes text, so it can raise a false alarm but never a false pass.</para>
/// </summary>
public class RedactionArchitectureTests
{
    private const string Service = "Excise.App/Services/RedactionService.cs";          // GUI orchestrator
    private const string DocumentApi = "Excise.Core/Redaction/PdfDocumentRedactionExtensions.cs"; // doc.RedactText (#928)
    private const string PageApi = "Excise.Core/Redaction/PdfPageRedactionExtensions.cs";     // page.RedactArea
    private const string PagePass = "Excise.Core/Redaction/PageAreaRedaction.cs";             // the steps both go through
    private const string Glyph = "Excise.Core/Redaction/GlyphRemover.cs";
    private const string Selection = "Excise.Core/Redaction/GlyphSelection.cs";           // which glyphs go
    private const string BlockWriter = "Excise.Core/Redaction/TextObjectWriter.cs";        // the operators without them
    private const string Image = "Excise.Core/Redaction/ImageRedactor.cs";
    private const string Reconstructor = "Excise.Core/Redaction/OperationReconstructor.cs";
    private const string Parser = "Excise.Core/Content/ContentStreamParser.cs";
    private const string Writer = "Excise.Core/Content/ContentStreamWriter.cs";
    private const string EndToEnd = "Excise.Core.Tests/Text/Segmentation/PdfPageRedactionEndToEndTests.cs";

    private static readonly string[] Pipeline = { DocumentApi, PageApi, PagePass, Glyph, Selection, BlockWriter, Image, Reconstructor, Parser, Writer, Service, EndToEnd };

    // (file, pattern over code, what a miss means)
    private static readonly (string File, string Pattern, string Meaning)[] Delegations =
    {
        (DocumentApi, @"new PageAreaRedaction\(page,", "doc.RedactText no longer routes through the glyph-level page redaction"),
        (PageApi, @"new PageAreaRedaction\(page,", "page.RedactArea no longer routes through the glyph-level page redaction"),
        // The GUI applies its marks as one engine batch (#2066); the batch applies each through the report-returning
        // entry point of the same glyph-level path (#2037). Two links, two checks.
        (Service, @"AreaRedactionBatch\.Apply\(", "RedactionService no longer calls AreaRedactionBatch.Apply: redaction may be visual-only"),
        (PageApi, @"mark\.Page\.RedactAreasWithReport\(", "AreaRedactionBatch.Apply no longer calls page.RedactAreasWithReport: redaction may be visual-only"),
        (PagePass, "new GlyphRemover", "PageAreaRedaction no longer invokes GlyphRemover: glyphs would stay in the content stream"),
        (Glyph, @"new GlyphSelection\(", "GlyphRemover no longer chooses glyphs from the page's letters"),
        (Glyph, @"new TextObjectWriter\(", "GlyphRemover no longer rewrites the text operators"),
        (PagePass, @"ImageRedactor\.ProcessOperations\(", "PageAreaRedaction no longer invokes ImageRedactor: overlapping images would stay"),
        // The assertion FORM, not the word: `.Should().NotContain(` is an executed assertion or nothing.
        (EndToEnd, @"\.Should\(\)\.NotContain\(", "the end-to-end test no longer asserts the redacted text is gone from the content stream"),
    };

    private static readonly Regex Suspicious = new(
        @"TODO.*visual.*only|HACK.*just.*draw.*black|simplif.*redaction|skip.*content.*removal|visual.?only redaction", RegexOptions.IgnoreCase);
    // #1090: these deleted a whole text-showing operator to remove one word (0 firings in 235 pairs; #1038 destroyed
    // 545 of 568 characters with the same shape). A page that cannot be redacted reports RemovalUnverified instead.
    private static readonly Regex WholeOperator = new("RemoveTextShowingOperatorsContaining|RemoveTextLinesStillContaining|RemoveIntersectingOperators");

    /// <summary>Drop everything after `//` and every block-comment continuation line.</summary>
    internal static string CodeOnly(string text) => string.Join('\n', text.Split('\n')
        .Where(l => !l.TrimStart().StartsWith('*'))
        .Select(l => l.IndexOf("//", StringComparison.Ordinal) is var i and >= 0 ? l[..i] : l));

    internal static List<string> Check(IReadOnlyDictionary<string, string> files)
    {
        var failures = Pipeline.Where(f => !files.ContainsKey(f)).Select(f => $"SECURITY: {f} is missing; the glyph-level pipeline is incomplete").ToList();
        foreach (var (file, pattern, meaning) in Delegations)
            if (files.TryGetValue(file, out var text) && !Regex.IsMatch(CodeOnly(text), pattern))
                failures.Add($"SECURITY: {meaning} ({file})");
        foreach (var file in new[] { Service, Glyph, Selection, BlockWriter, PageApi, PagePass })
            if (files.TryGetValue(file, out var text) && Suspicious.IsMatch(text))
                failures.Add($"a comment in {file} suggests a planned visual-only downgrade");
        foreach (var file in new[] { PageApi, PagePass, Glyph, Selection, BlockWriter, DocumentApi })
            if (files.TryGetValue(file, out var text) && WholeOperator.IsMatch(text))
                failures.Add($"a whole-operator removal path is back in {file} (#1090, #1038)");
        return failures;
    }

    private static Dictionary<string, string> RealFiles() => Pipeline
        .Where(f => File.Exists(Path.Combine(RepoText.Root, f)))
        .ToDictionary(f => f, f => File.ReadAllText(Path.Combine(RepoText.Root, f)), StringComparer.Ordinal);

    [Fact]
    public void TheGlyphLevelPipeline_IsIntact() => Check(RealFiles()).Should().BeEmpty();

    [Theory]
    // #941's two measured downgrades: the delegation replaced by a box, with doc comments still naming RedactArea.
    [InlineData(DocumentApi, @"new PageAreaRedaction\(page,", "AppendBlackRectangle(page,", "doc.RedactText no longer routes")]
    [InlineData(PageApi, @"new PageAreaRedaction\(page,", "AppendBlackRectangle(page,", "page.RedactArea no longer routes")]
    [InlineData(Service, @"AreaRedactionBatch\.Apply\(", "AppendBlackRectangle(", "RedactionService no longer calls")]
    [InlineData(PageApi, @"mark\.Page\.RedactAreasWithReport\(", "mark.Page.AppendBlackRectangle(", "no longer calls page.RedactAreasWithReport")]
    [InlineData(PagePass, @"GlyphRemover", "Removed", "no longer invokes GlyphRemover")]
    [InlineData(EndToEnd, @"\.Should\(\)\.NotContain\(", ".Should().Contain(", "no longer asserts the redacted text is gone")]
    [InlineData(Glyph, @"^", "// TODO: visual only for now\n", "planned visual-only downgrade")]
    [InlineData(PageApi, @"^", "static void RemoveIntersectingOperators() { }\n", "whole-operator removal path is back")]
    public void APlantedDowngrade_Fails(string file, string find, string replace, string expected)
    {
        var files = RealFiles();
        var mutated = Regex.Replace(files[file], find, replace.Replace("$", "$$", StringComparison.Ordinal));
        mutated.Should().NotBe(files[file], "the plant must change the file");
        files[file] = mutated;
        Check(files).Should().Contain(f => f.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void AMentionInAComment_DoesNotSatisfyTheCheck()
    {
        var files = RealFiles();
        files[DocumentApi] = "/// Delegates to new PageAreaRedaction(page, ...).\n// new PageAreaRedaction(page, areas)\nclass X { void F() { AppendBlackRectangle(); } }";
        Check(files).Should().ContainSingle().Which.Should().Contain("doc.RedactText no longer routes");
    }

    [Fact]
    public void AMissingStage_Fails()
    {
        var files = RealFiles();
        files.Remove(Glyph);
        Check(files).Should().ContainSingle().Which.Should().Contain(Glyph);
    }
}
