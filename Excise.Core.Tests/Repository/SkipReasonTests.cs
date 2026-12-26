using System.Text;
using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// Every skip names why it skipped (#2825). A green run that skipped the corpus is not a full pass:
/// the local gate notes count those skips, and this test fails when a skip has no reason.
/// </summary>
public class SkipReasonTests
{
    private static readonly Regex Call = new(
        @"(?:Xunit\.)?Assert\.(SkipUnless|SkipWhen|Skip)\s*\(", RegexOptions.Compiled);

    [Fact]
    public void EverySkip_HasAReason()
    {
        var missing = new List<string>();
        var total = 0;
        foreach (var (path, text) in TestSources())
        {
            foreach (Match match in Call.Matches(text))
            {
                total++;
                var args = Arguments(text, match.Index + match.Length);
                var kind = match.Groups[1].Value;
                var reason = args.Count == 0 ? "" : args[^1];
                var needsReason = kind == "Skip" ? args.Count >= 1 : args.Count >= 2;
                if (!needsReason || IsEmptyReason(reason))
                    missing.Add($"{path}:{RepoText.LineOf(text, match.Index)}");
            }
        }

        total.Should().BeGreaterThan(0, "the checkout has skip sites to audit");
        missing.Should().BeEmpty("every Assert.Skip, SkipWhen and SkipUnless names why the test did not run");
    }

    [Fact]
    public void LocalGateNotes_CountCorpusAndOracleSkips_AndSayASkippedCorpusIsNotAFullPass()
    {
        var notes = File.ReadAllText(Path.Combine(RepoText.Root, "LOCAL_GATES.md"));
        var corpus = 0;
        var oracle = 0;
        var total = 0;
        foreach (var (_, text) in TestSources())
        {
            foreach (Match match in Call.Matches(text))
            {
                total++;
                var args = Arguments(text, match.Index + match.Length);
                var reason = args.Count == 0 ? "" : args[^1];
                if (LooksLikeCorpus(reason)) corpus++;
                else if (LooksLikeOracle(reason)) oracle++;
            }
        }

        notes.Should().Contain($"{total} skip sites");
        notes.Should().Contain($"{corpus} name a missing corpus or fixture");
        notes.Should().Contain($"{oracle} name a missing oracle or tool");
        notes.Should().Contain("A run that skipped the corpus is not a full pass");
    }

    private static IEnumerable<(string Path, string Text)> TestSources()
    {
        foreach (var directory in new[]
                 {
                     "Excise.Core.Tests", "Excise.Rendering.Tests", "Excise.App.Tests", "Excise.Cli.Tests",
                     "Excise.Avalonia.Tests", "Excise.Redaction.Tests", "Excise.Pages.Tests", "Excise.TestSupport",
                 })
        {
            foreach (var file in RepoText.Files(directory, "*.cs"))
                yield return file;
        }
    }

    private static bool LooksLikeCorpus(string reason) =>
        Regex.IsMatch(reason, @"corpus|fixture|test-pdfs|not present|download", RegexOptions.IgnoreCase);

    private static bool LooksLikeOracle(string reason) =>
        Regex.IsMatch(reason, @"mutool|qpdf|pdftotext|ghostscript|pdftocairo|pdfium|oracle|veraPDF|verapdf|not installed|not on PATH|\btool\b",
            RegexOptions.IgnoreCase);

    private static bool IsEmptyReason(string reason)
    {
        var trimmed = reason.Trim();
        if (trimmed.Length == 0) return true;
        if (trimmed is "null" or "string.Empty") return true;
        if (trimmed is "\"\"" or "\"\"" or "@\"\"" or "$\"\"") return true;
        return Regex.IsMatch(trimmed, @"^\$?@?""\s*""$");
    }

    /// <summary>Split a call's arguments, respecting strings and nested parentheses.</summary>
    internal static List<string> Arguments(string text, int start)
    {
        var args = new List<string>();
        var current = new StringBuilder();
        var depth = 1;
        for (var i = start; i < text.Length && depth > 0; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                current.Append(c);
                i++;
                while (i < text.Length)
                {
                    current.Append(text[i]);
                    if (text[i] == '\\' && i + 1 < text.Length)
                    {
                        current.Append(text[i + 1]);
                        i += 2;
                        continue;
                    }
                    if (text[i] == c) break;
                    i++;
                }
                continue;
            }
            if (c == '(') depth++;
            else if (c == ')')
            {
                depth--;
                if (depth == 0)
                {
                    args.Add(current.ToString().Trim());
                    break;
                }
            }
            if (c == ',' && depth == 1)
            {
                args.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }
            if (depth > 0) current.Append(c);
        }
        return args;
    }
}
