using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// #2633: values a form's JavaScript keeps on an object under a name of its own, as <c>this.checked = true</c> does.
/// All of an object's are one text, so that a script's changes are compared, undone and carried on like its presence.
/// They last while the form is open and are never written to the file.
/// </summary>
internal static partial class XfaOwnValues
{
    /// <summary>Characters one object may hold.</summary>
    private const int MaxLength = 20_000;

    /// <summary>What <paramref name="held"/> has under a name: text, a number, true or false, or null. False when there is none.</summary>
    public static bool TryGet(string? held, string name, out object? value)
    {
        foreach (var (at, was) in Read(held))
        {
            if (at == name)
            {
                value = was;
                return true;
            }
        }
        value = null;
        return false;
    }

    /// <summary><paramref name="held"/> with a name set; null when the value can't be kept.</summary>
    public static string? With(string? held, string name, object? value)
    {
        if (value is not (null or string or double or bool))
            return null;
        var all = new SortedDictionary<string, object?>(Read(held).ToDictionary(p => p.Name, p => p.Value), StringComparer.Ordinal) { [name] = value };
        var text = new StringBuilder();
        foreach (var (at, now) in all)
        {
            var (kind, content) = now switch
            {
                null => ('0', ""),
                string s => ('s', s),
                double d => ('d', d.ToString("R", CultureInfo.InvariantCulture)),
                _ => ('b', (bool)now ? "1" : ""),
            };
            text.Append(at).Append(':').Append(kind).Append(content.Length).Append(':').Append(content);
        }
        return text.Length > MaxLength ? null : text.ToString();
    }

    private static IEnumerable<(string Name, object? Value)> Read(string? held)
    {
        for (var at = 0; at < (held?.Length ?? 0);)
        {
            var nameEnd = held!.IndexOf(':', at);
            var start = held.IndexOf(':', nameEnd + 2) + 1;
            var length = int.Parse(held.AsSpan(nameEnd + 2, start - nameEnd - 3), CultureInfo.InvariantCulture);
            var content = held.Substring(start, length);
            yield return (held[at..nameEnd], held[nameEnd + 1] switch
            {
                's' => content,
                'd' => double.Parse(content, CultureInfo.InvariantCulture),
                'b' => content.Length > 0,
                _ => null,
            });
            at = start + length;
        }
    }

    /// <summary>
    /// The names the form's scripts set on something and that XFA itself has not. Only these read as undefined before
    /// they are set; any other name excise doesn't know ends the script.
    /// </summary>
    public static IReadOnlySet<string> NamesSetIn(XElement template) => template.DescendantsAndSelf()
        .Where(e => e.Name.LocalName == "script").SelectMany(e => Assignment().Matches(e.Value)).Select(m => m.Groups[1].Value)
        .Where(IsOwnName).ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\.\s*([A-Za-z_]\w*)\s*=(?!=)", RegexOptions.CultureInvariant)]
    private static partial Regex Assignment();

    public static bool IsOwnName(string name) => !XfaNames.Contains(name);

    // The properties and children of the form's objects in XFA 3.3's scripting object model.
    private static readonly FrozenSet<string> XfaNames = ("access accessKey activity after afterTarget all allowMacro anchorType area assist base before beforeTarget bind bindItems blank "
        + "bookend border borderColor borderWidth boundItem break breakAfter breakBefore calculate caption circular classAll classIndex className "
        + "colSpan columnWidths commitKey connect content contentArea contentType count dataNode desc draw editValue error errorText event exObject exclGroup extras field "
        + "fillColor font fontColor form format formatMessage formattedValue formatTest fullText h hAlign href id index initial instanceIndex "
        + "instanceManager isContainer isNull items keep layout leader length locale mandatory mandatoryMessage margin max maxH maxW mergeMode "
        + "message min minH minW model name nodes ns nullTest numPattern occur oneOfChild overflow overflowTarget override pageArea pageSet para parent parentSubform picture "
        + "presence proto rawValue ready recordsAfter recordsBefore ref relation relevant reserve restoreState rotate save scope scriptTest "
        + "selectedIndex selectedMember setProperty size somExpression stroke style subform subformSet target textEntry this title toolTip trailer "
        + "transient traversal typeface ui use usehref vAlign validate validationMessage value variables w weight x y").Split(' ').ToFrozenSet(StringComparer.Ordinal);
}
