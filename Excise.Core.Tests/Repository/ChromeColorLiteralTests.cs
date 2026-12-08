using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// #1827, #1992: app chrome takes its colours from tokens (Excise.App/Styles/Brushes.axaml), so light/dark and
/// the design system switch it in one place. A literal colour in a view stays the same in every theme. This scans
/// Excise.App/Views/*.axaml and Excise.App/Styles/Controls.axaml for colour literals in colour attributes and
/// Setters, and fails any not in tests/chrome-color-allowlist.tsv. Allowlist counts are exact, so one more swatch
/// and a stale row both fail.
/// </summary>
public class ChromeColorLiteralTests
{
    private const string Named =
        "White|Black|Red|Green|Blue|Yellow|Orange|OrangeRed|Gray|Grey|LightGray|DarkGray|" +
        "Silver|WhiteSmoke|Gainsboro|Purple|Pink|Brown|Navy|Teal|Maroon|Olive|Lime|Aqua|Fuchsia|" +
        "DodgerBlue|SteelBlue|SlateGray|Crimson|Gold|Ivory|Beige|Khaki|Coral|Tomato|Salmon";
    private const string Literal = "(#[0-9A-Fa-f]{3,8}|(?:" + Named + "))";
    private const string ColorProps = "Background|Foreground|BorderBrush|Fill|Stroke|Color|CaretBrush|SelectionBrush";
    private static readonly Regex Attribute = new(@"\b(?:" + ColorProps + ")=\"" + Literal + "\"", RegexOptions.Compiled);
    private static readonly Regex Setter = new(@"<Setter\s+Property=""(?:" + ColorProps + @")""\s+Value=""" + Literal + "\"", RegexOptions.Compiled);

    private static string Normalize(string literal) => literal.StartsWith('#') ? literal.ToUpperInvariant() : literal;

    /// <summary>(file, literal) -> count of colour literals in the given files.</summary>
    internal static Dictionary<(string File, string Literal), int> Count(IEnumerable<(string Path, string Text)> files)
    {
        var found = new Dictionary<(string, string), int>();
        foreach (var (path, raw) in files)
        {
            var text = RepoText.BlankXmlComments(raw);
            foreach (var m in Attribute.Matches(text).Concat(Setter.Matches(text)))
            {
                var key = (path, Normalize(m.Groups[1].Value));
                found[key] = found.GetValueOrDefault(key) + 1;
            }
        }
        return found;
    }

    internal static Dictionary<(string File, string Literal), int> ParseAllowlist(IEnumerable<string> lines)
    {
        var allowed = new Dictionary<(string, string), int>();
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var cols = line.Split('\t');
            (cols.Length >= 4 && !string.IsNullOrWhiteSpace(cols[3])).Should()
                .BeTrue($"an allowlist row needs file, literal, count and reason: '{line}'");
            allowed[(cols[0], Normalize(cols[1]))] = int.Parse(cols[2], System.Globalization.CultureInfo.InvariantCulture);
        }
        return allowed;
    }

    /// <summary>Literals over their allowance, and allowlist rows the files no longer use.</summary>
    internal static List<string> Violations(
        Dictionary<(string File, string Literal), int> found, Dictionary<(string File, string Literal), int> allowed)
    {
        var bad = found.Where(f => f.Value > allowed.GetValueOrDefault(f.Key))
            .Select(f => $"{f.Key.File} {f.Key.Literal} x{f.Value} (allowed {allowed.GetValueOrDefault(f.Key)}): use a token from Styles/Brushes.axaml");
        var stale = allowed.Where(a => found.GetValueOrDefault(a.Key) < a.Value)
            .Select(a => $"stale allowlist row: {a.Key.File} {a.Key.Literal} allowed {a.Value}, found {found.GetValueOrDefault(a.Key)}");
        return bad.Concat(stale).OrderBy(s => s, StringComparer.Ordinal).ToList();
    }

    [Fact]
    public void ChromeViews_UseOnlyAllowlistedColourLiterals()
    {
        var files = RepoText.Files("Excise.App/Views", "*.axaml", recursive: false);
        files.Should().NotBeEmpty();
        files.Add(("Excise.App/Styles/Controls.axaml", File.ReadAllText(Path.Combine(RepoText.Root, "Excise.App", "Styles", "Controls.axaml"))));
        var allowed = ParseAllowlist(File.ReadLines(Path.Combine(RepoText.Root, "tests", "chrome-color-allowlist.tsv")));

        Violations(Count(files), allowed).Should().BeEmpty();
    }

    [Fact]
    public void AnUnlistedLiteral_AndAStaleRow_BothFail()
    {
        var files = new[]
        {
            ("V.axaml", "<Border Background=\"#abcdef\"/>\n<Setter Property=\"Foreground\" Value=\"Red\"/>\n" +
                        "<!-- <Border Background=\"#123456\"/> -->"),
        };
        var allowed = ParseAllowlist(new[] { "V.axaml\t#ABCDEF\t1\tdocument data", "V.axaml\t#000000\t1\tgone" });

        Violations(Count(files), allowed).Should().Equal(
            "V.axaml Red x1 (allowed 0): use a token from Styles/Brushes.axaml",
            "stale allowlist row: V.axaml #000000 allowed 1, found 0");
    }
}
