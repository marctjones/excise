using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Text;
using Excise.Core.Redaction;
using Excise.ReferenceTools;
using Excise.Rendering.Verification;
using Excise.TestSupport;
using Xunit;

namespace Excise.Rendering.Tests.Differential;

/// <summary>
/// #2173: redact a word from every Isartor PDF/A-1b file and leak-scan the saved
/// bytes. The suite is built from deliberately odd structure (encryption,
/// incremental updates, unusual xref and trailer layouts, embedded files,
/// outlines, XMP), and those shapes are where text survives in a revision or an
/// object the redactor did not read.
/// </summary>
/// <remarks>
/// <para><b>An independent reader picks the term, not excise.</b> mutool picks it,
/// or pdftotext where mutool has no usable word: the longest letters-only word
/// of 4 or more letters, ordinal tie-break, on the first page that has one (see
/// <see cref="ChooseTerm"/>). If a reader reads text that excise cannot find,
/// the row goes red. That is the blindness CLAUDE.md rule 5 warns about, and it
/// must not pass quietly.</para>
///
/// <para><b>Oracles.</b> <see cref="SavedPdfLeakScanner.FindTerm"/> searches the
/// saved bytes and inflated streams. mutool and pdftotext read every page of the
/// saved file. If the saved file is encrypted (excise keeps encryption on save),
/// qpdf decrypts it first so the byte scan is not vacuous. No encrypted Isartor
/// file has text today, so that path does not run yet.</para>
///
/// <para><b>Measured 2026-12-18:</b> 32 files redacted, none leaks. The other 172
/// are in <see cref="Unscanned"/>.</para>
/// </remarks>
[Trait("Kind", "Oracle")]
public sealed class IsartorRedactionLeakOracleTests
{
    private const string SentinelNoCorpus = "<no-isartor-corpus>";
    private const int FixtureCount = 204;

    private static readonly Regex Word = new(@"\p{L}{4,}", RegexOptions.CultureInvariant);

    private enum Reason
    {
        /// <summary>Neither reader reads a word of 4 or more letters on any page.</summary>
        NoWord,
        /// <summary>A reader reads words, but each one also occurs in the file's syntax (see <see cref="ChooseTerm"/>).</summary>
        NoUsableWord,
        /// <summary>Neither mutool nor pdftotext reads the input.</summary>
        Unreadable,
    }

    /// <summary>
    /// Files with no term to redact, and why. A row for one of them asserts the
    /// same reason still holds, so a file that gains a usable term is redacted
    /// instead of being skipped. 172 of 204, measured 2026-12-18; the other
    /// 32 are redacted.
    /// </summary>
    private static readonly Dictionary<string, Reason> Unscanned = new(StringComparer.Ordinal)
    {
        // NoUsableWord: 3. Their only words occur in syntax too: "text" in a font
        // program's glyph names (6-3-7-t02, 6-3-7-t03), "field" in the form's syntax (6-9-t01).
        ["isartor-6-3-7-t02-fail-a.pdf"] = Reason.NoUsableWord,
        ["isartor-6-3-7-t03-fail-a.pdf"] = Reason.NoUsableWord,
        ["isartor-6-9-t01-fail-a.pdf"] = Reason.NoUsableWord,
        // NoWord: 169. Most Isartor files draw nothing or only short marks; 6-2-10-t01
        // also has an unknown operator mutool refuses (pdftotext reads no text either).
        ["isartor-6-1-10-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-10-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-1-10-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-1-11-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-11-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-12-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-12-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-1-12-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-1-12-t01-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-1-13-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-2-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-2-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-3-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-3-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-3-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-3-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-4-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-4-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-6-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t04-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-1-7-t04-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t05-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-1-8-t06-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-10-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-10-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-10-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-2-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-2-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-2-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-2-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t02-fail-j.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t03-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t03-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t03-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t03-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t04-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t04-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t04-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t05-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-3-t05-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-4-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-3-4-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-4-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-4-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-4-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-4-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-5-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-6-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-7-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-7-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t01-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-2-8-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-2-9-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-3-4-t01-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-3-4-t01-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-3-4-t01-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-4-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-4-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-4-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-4-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-4-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-4-t05-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t01-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-5-2-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t02-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t02-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t03-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t03-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-5-3-t03-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t01-fail-i.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t02-fail-i.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t03-fail-i.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-6-1-t04-fail-i.pdf"] = Reason.NoWord,
        ["isartor-6-6-2-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-11-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-11-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-7-11-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-7-11-t01-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-7-2-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-2-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-2-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-7-2-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-7-2-t03-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-3-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-3-t01-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-7-3-t01-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-7-5-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-5-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t01-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-a.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-b.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-c.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-d.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-e.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-f.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-g.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-h.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-i.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-j.pdf"] = Reason.NoWord,
        ["isartor-6-7-8-t02-fail-k.pdf"] = Reason.NoWord,
        ["isartor-6-7-9-t01-fail-a.pdf"] = Reason.NoWord,
    };

    private static string? FixtureDirectory() =>
        TestRepoLayout.FindDirectory("test-pdfs", "isartor", "Isartor testsuite", "PDFA-1b");

    public static IEnumerable<object[]> Fixtures()
    {
        var dir = FixtureDirectory();
        if (dir == null)
        {
            yield return [SentinelNoCorpus];
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(dir, "*.pdf", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
            yield return [Path.GetRelativePath(dir, path)];
    }

    /// <summary>
    /// The longest letters-only word of 4+ letters, ordinal tie-break, on the first
    /// page that has a usable one. A word is usable only when every occurrence of it
    /// in the decoded input (<paramref name="decodedInput"/>, qpdf's dump) stands
    /// as a whole word. The byte scan is a substring search: a word that is also a
    /// PDF name (<c>/TrueType</c>) or sits inside a longer run (a glyph name like
    /// <c>filetalltext</c> in a font program) would be found in syntax the
    /// redaction must keep, and no row could pass.
    /// </summary>
    internal static string? ChooseTerm(IReadOnlyList<string> pages, string decodedInput)
    {
        foreach (var page in pages)
        {
            var term = Word.Matches(page).Select(m => m.Value)
                .Distinct(StringComparer.Ordinal)
                .Where(w => OnlyWholeWords(decodedInput, w))
                .OrderByDescending(w => w.Length)
                .ThenBy(w => w, StringComparer.Ordinal)
                .FirstOrDefault();
            if (term != null) return term;
        }

        return null;
    }

    private static bool OnlyWholeWords(string haystack, string word)
    {
        for (var at = haystack.IndexOf(word, StringComparison.Ordinal);
             at >= 0;
             at = haystack.IndexOf(word, at + 1, StringComparison.Ordinal))
        {
            var before = at == 0 ? ' ' : haystack[at - 1];
            var after = at + word.Length >= haystack.Length ? ' ' : haystack[at + word.Length];
            if (char.IsLetter(before) || before == '/' || char.IsLetter(after)) return false;
        }

        return true;
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void RedactingAWordAnIndependentReaderReads_RemovesItFromTheSavedBytes_AndFromBothReaders(string relativePath)
    {
        Assert.SkipWhen(relativePath == SentinelNoCorpus, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));
        OracleTools.Require(MutoolReferenceRenderer.IsAvailable, "mutool reads the term before and after redaction");
        OracleTools.Require(PdftotextTextExtractor.IsAvailable, "pdftotext reads the term before and after redaction");
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf counts pages, dumps the input and decrypts the output");

        var file = Path.GetFileName(relativePath);
        var inputPath = Path.Combine(FixtureDirectory()!, relativePath);
        var input = File.ReadAllBytes(inputPath);

        var pageCount = QpdfReferenceTool.PageCount(inputPath);
        pageCount.Should().NotBeNull($"qpdf must count the pages of {file}");
        var before = Readings(inputPath, pageCount!.Value);
        var dump = QpdfReferenceTool.DecodedObjectDump(inputPath);
        dump.Should().NotBeNull($"qpdf must dump {file}");
        var decodedInput = System.Text.Encoding.Latin1.GetString(dump!);

        // MuPDF first; Poppler only where MuPDF has no usable word (it reads
        // isartor-6-3-3-3-t02's vertical CID text one glyph per line).
        string? term = null, reader = null;
        foreach (var (tool, pages) in before)
        {
            term = ChooseTerm(pages, decodedInput);
            if (term == null) continue;
            reader = tool;
            break;
        }

        if (term == null)
        {
            var reason = before.Count == 0 ? Reason.Unreadable
                : before.Any(r => r.Pages.Any(p => Word.IsMatch(p))) ? Reason.NoUsableWord
                : Reason.NoWord;
            Unscanned.Should().ContainKey(file, $"{file} has no term to redact ({reason}); pin it in Unscanned");
            Unscanned[file].Should().Be(reason, $"{file} has no term to redact");
            return;
        }

        Unscanned.Should().NotContainKey(file,
            $"{reader} now reads the usable term \"{term}\" in {file}: remove it from Unscanned so it is redacted");
        string.Concat(before.Single(r => r.Tool == reader).Pages).Should().Contain(term,
            "the check can fail only if an independent reader reads the term in the input");

        var outputs = new List<string>();
        try
        {
            byte[] saved;
            string report;
            using (var doc = PdfDocument.Open(input))
            {
                var result = doc.RedactText(term, RedactionOptions.Default);
                report = result.ToString();
                saved = doc.SaveToBytes();
            }

            var outputPath = Temp(outputs);
            File.WriteAllBytes(outputPath, saved);

            var scanned = saved;
            if (QpdfReferenceTool.IsEncrypted(outputPath) == true)
            {
                OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf decrypts the saved file for the byte scan");
                var decrypted = Temp(outputs);
                QpdfReferenceTool.Decrypt(outputPath, decrypted, uncompressStreams: true)
                    .Should().BeTrue($"qpdf must decrypt excise's saved {file}");
                scanned = File.ReadAllBytes(decrypted);
            }

            var byteHits = SavedPdfLeakScanner.FindTerm(scanned, term);
            var after = Readings(outputPath, pageCount.Value);
            after.Select(r => r.Tool).Should().Contain(reader!, $"{reader} must read the redacted {file}");
            var textHits = after
                .SelectMany(r => r.Pages.Select((text, i) => (r.Tool, page: i + 1, text)))
                .Where(p => p.text.Contains(term, StringComparison.Ordinal))
                .Select(p => $"{p.Tool} page {p.page}")
                .ToList();
            var leaks = byteHits.Concat(textHits).ToList();
            TestContext.Current.TestOutputHelper?.WriteLine(
                $"{file}: term \"{term}\" ({reader}), leaks [{string.Join("; ", leaks)}]");

            leaks.Should().BeEmpty(
                $"\"{term}\" was redacted from {file} and must be gone from the saved file. Redaction report:\n{report}");
        }
        finally
        {
            foreach (var path in outputs)
                File.Delete(path);
        }
    }

    [Fact]
    public void TheSuite_HasEveryFixture_AndNoStalePins()
    {
        var dir = FixtureDirectory();
        Assert.SkipWhen(dir == null, TestRepoLayout.AbsenceReason(
            "the Isartor PDF/A-1b suite", "test-pdfs/isartor/Isartor testsuite/PDFA-1b"));

        var files = Directory.EnumerateFiles(dir!, "*.pdf", SearchOption.AllDirectories)
            .Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        files.Should().HaveCount(FixtureCount, "the pinned Isartor release has 204 PDF/A-1b fixtures");
        Unscanned.Keys.Should().OnlyContain(f => files.Contains(f), "an Unscanned entry for a file that is gone is stale");
        Unscanned.Should().HaveCount(172, "measured 2026-12-18: 32 of the 204 files have a usable term");
    }

    /// <summary>Each independent reader that answers, with its text per page. A reader that refuses is left out.</summary>
    private static List<(string Tool, string[] Pages)> Readings(string path, int pageCount)
    {
        var readings = new List<(string Tool, string[] Pages)>();
        if (MutoolTextExtractor.ExtractAllPages(path, pageCount) is { } mutool) readings.Add(("mutool", mutool));
        if (PdftotextTextExtractor.ExtractAllPages(path, pageCount) is { } poppler) readings.Add(("pdftotext", poppler));
        return readings;
    }

    private static string Temp(List<string> outputs)
    {
        var path = Path.Combine(Path.GetTempPath(), $"isartor-leak-{Guid.NewGuid():N}.pdf");
        outputs.Add(path);
        return path;
    }
}
