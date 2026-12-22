using System.Text.RegularExpressions;
using AwesomeAssertions;

namespace Excise.Core.Tests.Repository;

/// <summary>
/// #1800: every <c>{DynamicResource X}</c> / <c>{StaticResource X}</c> in Excise.App/**/*.axaml names a key
/// the app defines with <c>x:Key="X"</c>. A DynamicResource whose key resolves to nothing leaves the property
/// unset and reports nothing; #1800 found three that had been dead since they were written.
/// It proves "defined somewhere in the app", not "defined in scope where it is used".
/// </summary>
public class XamlResourceKeyTests
{
    // Keys the loaded themes (Avalonia.Themes.Fluent2) provide, which the app therefore does
    // not define. Add one only after confirming the loaded theme resolves it, and say where.
    // SystemAccentColor and its shades: the theme sets them from the user's system accent; Styles/Brushes.axaml builds the accent brushes on them.
    private static readonly HashSet<string> ThemeKeys = new(
        [
            "SystemAccentColor",
            "SystemAccentColorDark1", "SystemAccentColorDark2", "SystemAccentColorDark3",
            "SystemAccentColorLight1", "SystemAccentColorLight2", "SystemAccentColorLight3",
            "ButtonForegroundDisabled", "ControlCornerRadius", "OverlayCornerRadius",
            // The theme's colours that Styles/Brushes.axaml names for the app (#2392).
            "SolidBackgroundFillColorBase", "SolidBackgroundFillColorTertiary", "SolidBackgroundFillColorQuarternary",
            "SubtleFillColorSecondary", "SubtleFillColorTertiary",
            "SystemFillColorCaution", "SystemFillColorCritical",
            // FluentAvalonia 3.1.0 defines these; Styles/NoticeBar.axaml colours its icons with them.
            "SystemFillColorSuccessBrush", "SystemFillColorCautionBrush", "SystemFillColorCriticalBrush",
            "TextFillColorPrimary", "TextFillColorSecondary",
        ],
        StringComparer.Ordinal);

    private static readonly Regex Reference = new(
        @"\{(Dynamic|Static)Resource\s+(?:ResourceKey\s*=\s*)?([A-Za-z_][A-Za-z0-9_.]*)", RegexOptions.Compiled);
    private static readonly Regex Definition = new(@"\bx:Key\s*=\s*""([^""{][^""]*)""", RegexOptions.Compiled);

    /// <summary>Undefined references in a set of (path, text) files, as "path:line: key".</summary>
    internal static List<string> FindUndefined(IEnumerable<(string Path, string Text)> files)
    {
        var defined = new HashSet<string>(StringComparer.Ordinal);
        var references = new List<(string Path, int Line, string Key)>();
        foreach (var (path, raw) in files)
        {
            var text = RepoText.BlankXmlComments(raw);
            foreach (Match m in Definition.Matches(text)) defined.Add(m.Groups[1].Value);
            foreach (Match m in Reference.Matches(text))
                references.Add((path, RepoText.LineOf(text, m.Index), m.Groups[2].Value));
        }
        references.Should().NotBeEmpty("a scan that finds no resource references is vacuous, or the pattern stopped matching");
        return references
            .Where(r => !defined.Contains(r.Key) && !ThemeKeys.Contains(r.Key))
            .Select(r => $"{r.Path}:{r.Line}: {r.Key}")
            .ToList();
    }

    [Fact]
    public void EveryResourceReferenceInTheApp_NamesADefinedKey()
    {
        var files = RepoText.Files("Excise.App", "*.axaml");
        files.Should().NotBeEmpty();
        FindUndefined(files).Should().BeEmpty("each DynamicResource or StaticResource must name an x:Key the app defines");
    }

    [Fact]
    public void AnUndefinedKey_IsFound_AndACommentedOutOneIsNot()
    {
        var planted = new[]
        {
            ("A.axaml", "<Style><SolidColorBrush x:Key=\"Defined\"/></Style>"),
            ("B.axaml", "<Border Background=\"{DynamicResource Defined}\"/>\n<Border Background=\"{StaticResource Missing}\"/>"),
            ("C.axaml", "<!-- <Border Background=\"{DynamicResource OnlyInAComment}\"/> -->\n<Border Background=\"{DynamicResource Defined}\"/>"),
        };
        FindUndefined(planted).Should().Equal("B.axaml:2: Missing");
    }
}
