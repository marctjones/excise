using System.Text;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// #1172, #2825: every skip names why it skipped, in code. A green run that skipped the corpus
/// is not a full corpus pass. This scan is the remaining checker: scripts/check-skip-budget.sh
/// left with the tier runner. It requires a reason argument; it does not judge whether the
/// reason is true.
/// </summary>
public class SkipReasonTests
{
    private const string SelfPath = "Excise.Core.Tests/Repository/SkipReasonTests.cs";

    private static readonly string[] TestProjects =
    [
        "Excise.App.Tests", "Excise.Avalonia.Tests", "Excise.Cli.Tests", "Excise.Core.Tests",
        "Excise.Copy.Tests", "Excise.Pages.Tests", "Excise.Redaction.Tests", "Excise.Rendering.Tests",
        "Excise.Commands.Tests", "Excise.Signatures.Tests", "Excise.Interchange.Tests", "Excise.Validation.Tests",
        "Excise.Authoring.Tests", "Excise.Assembly.Tests", "Excise.HiddenContent.Tests", "Excise.Unredact.Tests", "Excise.Safety.Tests",
        "Excise.Objects.Tests", "Excise.Fonts.Tests", "Excise.Content.Tests", "Excise.Xfa.Tests",
        "Excise.Drawing.Tests", "Excise.Annotations.Tests", "Excise.Forms.Tests", "Excise.Attachments.Tests",
        "Excise.TestSupport",
    ];

    [Fact]
    public void EverySkip_CarriesAReason()
    {
        var files = TestProjects
            .Where(p => Directory.Exists(Path.Combine(RepoText.Root, p)))
            .SelectMany(p => RepoText.Files(p, "*.cs"))
            .Where(f => f.Path != SelfPath)
            .ToList();
        files.Should().NotBeEmpty();
        MissingReasons(files).Should().BeEmpty();
    }

    [Theory]
    [InlineData("Assert.Skip();")]
    [InlineData("Assert.Skip(\"\");")]
    [InlineData("Assert.SkipWhen(path == null);")]
    [InlineData("Assert.SkipWhen(path == null, \"\");")]
    [InlineData("Assert.SkipUnless(File.Exists(path));")]
    [InlineData("Assert.SkipUnless(File.Exists(path), \"  \");")]
    [InlineData("[Fact(Skip = \"\")] public void T() {}")]
    [InlineData("[Theory(Skip = \"\")] public void T() {}")]
    public void ASkipWithoutAReason_Fails(string body)
        => MissingReasons([("Planted.cs", body)]).Should().NotBeEmpty();

    [Theory]
    [InlineData("Assert.Skip(\"corpus not present\");")]
    [InlineData("Assert.SkipWhen(path == null, TestRepoLayout.AbsenceReason(\"fixture\", rel));")]
    [InlineData("Assert.SkipUnless(File.Exists(path),\n    \"test-pdfs/pdfjs corpus not downloaded\");")]
    [InlineData("[Fact(Skip = NotRequested, SkipUnless = nameof(Requested))] public void T() {}")]
    [InlineData("// Assert.Skip();\nAssert.Skip(\"named\");")]
    public void ASkipWithAReason_Passes(string body)
        => MissingReasons([("Planted.cs", body)]).Should().BeEmpty();

    /// <summary>Every skip site that has no reason argument, or whose reason is an empty string.</summary>
    internal static List<string> MissingReasons(IReadOnlyCollection<(string Path, string Text)> files)
    {
        var missing = new List<string>();
        foreach (var (path, text) in files)
        {
            var code = MaskCommentsAndStrings(text);
            foreach (var site in FindAssertSkips(text, code))
            {
                var args = SplitArgs(site.Args);
                var reason = site.Kind == "Skip"
                    ? (args.Count >= 1 ? args[0] : null)
                    : (args.Count >= 2 ? args[1] : null);
                if (reason is null || IsEmptyReason(reason))
                    missing.Add($"{path}:{site.Line}: Assert.{site.Kind} has no reason");
            }

            foreach (var site in FindAttributeSkips(text, code))
            {
                if (IsEmptyReason(site.Reason))
                    missing.Add($"{path}:{site.Line}: [Fact/Theory(Skip)] has no reason");
            }
        }
        return missing;
    }

    private static bool IsEmptyReason(string reason)
    {
        var t = reason.Trim();
        if (t.Length == 0) return true;
        if (t is "\"\"" or "$\"\"" or "@\"\"" or "$@\"\"" or "@$\"" ) return true;
        if (t.Length >= 2 && t[0] == '"' && t[^1] == '"' && t[1..^1].Trim().Length == 0) return true;
        return false;
    }

    private readonly record struct AssertSkip(string Kind, string Args, int Line);
    private readonly record struct AttributeSkip(string Reason, int Line);

    /// <summary>Same length as <paramref name="text"/>; comments and string contents become spaces.</summary>
    private static string MaskCommentsAndStrings(string text)
    {
        var chars = text.ToCharArray();
        var i = 0;
        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '/')
            {
                while (i < text.Length && text[i] != '\n') chars[i++] = ' ';
                continue;
            }
            if (i + 1 < text.Length && text[i] == '/' && text[i + 1] == '*')
            {
                chars[i++] = ' ';
                chars[i++] = ' ';
                while (i + 1 < text.Length && !(text[i] == '*' && text[i + 1] == '/'))
                {
                    if (text[i] != '\n') chars[i] = ' ';
                    i++;
                }
                if (i < text.Length) chars[i++] = ' ';
                if (i < text.Length) chars[i++] = ' ';
                continue;
            }
            if (TrySkipString(text, ref i, chars)) continue;
            i++;
        }
        return new string(chars);
    }

    private static List<AssertSkip> FindAssertSkips(string text, string code)
    {
        var found = new List<AssertSkip>();
        var i = 0;
        while (i < code.Length)
        {
            i = code.IndexOf("Assert.Skip", i, StringComparison.Ordinal);
            if (i < 0) break;
            if (i > 0 && (char.IsLetterOrDigit(code[i - 1]) || code[i - 1] == '_'))
            {
                i += 11;
                continue;
            }
            var after = i + "Assert.Skip".Length;
            var kind = "Skip";
            if (StartsAt(code, after, "Unless")) { kind = "SkipUnless"; after += 6; }
            else if (StartsAt(code, after, "When")) { kind = "SkipWhen"; after += 4; }
            after = SkipSpace(code, after);
            if (after >= code.Length || code[after] != '(')
            {
                i += 11;
                continue;
            }
            var close = MatchingParen(code, after);
            if (close < 0)
            {
                found.Add(new AssertSkip(kind, "", LineOf(text, i)));
                break;
            }
            found.Add(new AssertSkip(kind, text[(after + 1)..close], LineOf(text, i)));
            i = close + 1;
        }
        return found;
    }

    private static List<AttributeSkip> FindAttributeSkips(string text, string code)
    {
        var found = new List<AttributeSkip>();
        foreach (var marker in new[] { "[Fact", "[Theory", "[FixedAvaloniaFact", "[FixedAvaloniaTheory" })
        {
            var i = 0;
            while (i < code.Length)
            {
                i = code.IndexOf(marker, i, StringComparison.Ordinal);
                if (i < 0) break;
                var open = code.IndexOf('(', i);
                var closeBracket = code.IndexOf(']', i);
                if (open < 0 || (closeBracket >= 0 && closeBracket < open))
                {
                    i += marker.Length;
                    continue;
                }
                var close = MatchingParen(code, open);
                if (close < 0) break;
                var inside = text[(open + 1)..close];
                var skipAt = IndexOfTopLevel(MaskCommentsAndStrings(inside), "Skip");
                if (skipAt >= 0)
                {
                    var eq = SkipSpace(inside, skipAt + 4);
                    if (eq < inside.Length && inside[eq] == '=')
                    {
                        var valueStart = SkipSpace(inside, eq + 1);
                        var valueEnd = valueStart;
                        while (valueEnd < inside.Length && inside[valueEnd] != ',') valueEnd++;
                        found.Add(new AttributeSkip(inside[valueStart..valueEnd], LineOf(text, i)));
                    }
                    else
                        found.Add(new AttributeSkip("", LineOf(text, i)));
                }
                i = close + 1;
            }
        }
        return found;
    }

    private static List<string> SplitArgs(string args)
    {
        var parts = new List<string>();
        var buf = new StringBuilder();
        var depth = 0;
        var i = 0;
        while (i < args.Length)
        {
            var c = args[i];
            if (TrySkipString(args, ref i, mask: null, buf)) continue;
            if (c is '(' or '[' or '{') { depth++; buf.Append(c); i++; continue; }
            if (c is ')' or ']' or '}') { depth--; buf.Append(c); i++; continue; }
            if (c == ',' && depth == 0)
            {
                parts.Add(buf.ToString().Trim());
                buf.Clear();
                i++;
                continue;
            }
            buf.Append(c);
            i++;
        }
        if (buf.Length > 0 || parts.Count > 0) parts.Add(buf.ToString().Trim());
        return parts;
    }

    private static int IndexOfTopLevel(string text, string needle)
    {
        var i = 0;
        var depth = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '(' or '[' or '{') { depth++; i++; continue; }
            if (c is ')' or ']' or '}') { depth--; i++; continue; }
            if (depth == 0 && StartsAt(text, i, needle)
                && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && (i + needle.Length >= text.Length || !char.IsLetterOrDigit(text[i + needle.Length])))
                return i;
            i++;
        }
        return -1;
    }

    private static int MatchingParen(string code, int open)
    {
        var depth = 0;
        for (var i = open; i < code.Length; i++)
        {
            if (code[i] == '(') depth++;
            else if (code[i] == ')')
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static bool TrySkipString(string text, ref int i, char[]? mask, StringBuilder? sink = null)
    {
        var p = i;
        while (p < text.Length && text[p] is '$' or '@') p++;
        if (p >= text.Length || text[p] != '"') return false;
        var interpolated = text[i..p].Contains('$');
        var verbatim = text[i..p].Contains('@');
        if (p + 2 < text.Length && text[p + 1] == '"' && text[p + 2] == '"')
        {
            var end = text.IndexOf("\"\"\"", p + 3, StringComparison.Ordinal);
            var stop = end < 0 ? text.Length : end + 3;
            sink?.Append(text[i..stop]);
            Blank(mask, text, i, stop);
            i = stop;
            return true;
        }
        p++;
        while (p < text.Length)
        {
            if (verbatim)
            {
                if (text[p] == '"')
                {
                    if (p + 1 < text.Length && text[p + 1] == '"') { p += 2; continue; }
                    p++;
                    break;
                }
                p++;
                continue;
            }
            if (text[p] == '\\') { p += Math.Min(2, text.Length - p); continue; }
            if (interpolated && text[p] == '{')
            {
                var depth = 1;
                p++;
                while (p < text.Length && depth > 0)
                {
                    if (text[p] == '{') depth++;
                    else if (text[p] == '}') depth--;
                    p++;
                }
                continue;
            }
            if (text[p] == '"') { p++; break; }
            p++;
        }
        var stopAt = Math.Min(p, text.Length);
        sink?.Append(text[i..stopAt]);
        Blank(mask, text, i, stopAt);
        i = stopAt;
        return true;
    }

    private static void Blank(char[]? mask, string text, int start, int end)
    {
        if (mask is null) return;
        for (var i = start; i < end; i++)
            if (text[i] != '\n') mask[i] = ' ';
    }

    private static int SkipSpace(string text, int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        return i;
    }

    private static bool StartsAt(string text, int i, string value) =>
        i + value.Length <= text.Length && text.AsSpan(i, value.Length).SequenceEqual(value);

    private static int LineOf(string text, int index) => RepoText.LineOf(text, index);
}
