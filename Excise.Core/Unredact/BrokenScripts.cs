using System.Text.RegularExpressions;
using Excise.XfaJavaScript;

namespace Excise.Core.Redaction.Recovery;

/// <summary>
/// Scripts that a word was cut out of: what is left is no longer JavaScript, is almost a name JavaScript or Acrobat has,
/// or asks for a field under a name that is almost a field's. The scripts are read and never run.
/// </summary>
internal static partial class BrokenScripts
{
    internal readonly record struct Script(string Source, int PageNumber);

    /// <summary>Longer scripts are libraries; trying words in them would take too long.</summary>
    private const int MaxLengthToMend = 100_000;

    [GeneratedRegex(@"\bgetField\s*\(\s*([""'])([^""'\\\r\n]+)\1\s*\)")]
    private static partial Regex FieldCall();

    [GeneratedRegex(@"(?:(?<object>[A-Za-z_$][\w$]*)\s*)?\.\s*(?<name>[A-Za-z_$][\w$]*)(?<call>\s*\()?")]
    private static partial Regex Member();

    [GeneratedRegex(@"(?<![\w$.]|\.\s|function\s)(?<name>[A-Za-z_$][\w$]*)\s*\(")]
    private static partial Regex Call();

    [GeneratedRegex(@"(?<![\w$.])[A-Za-z_$][\w$]*")]
    private static partial Regex Identifier();

    [GeneratedRegex(@"\b(?:var|function)\s+([A-Za-z_$][\w$]*)|([A-Za-z_$][\w$]*)\s*(?:=(?!=)|:)")]
    private static partial Regex Declaration();

    [GeneratedRegex(@"//[^\r\n]*|/\*.*?\*/|""(?:[^""\\\r\n]|\\.)*""|'(?:[^'\\\r\n]|\\.)*'", RegexOptions.Singleline)]
    private static partial Regex StringOrComment();

    [GeneratedRegex(@"(?:(?:^|[;{}])\s*(?<open>\()\s*(?:[""'][^""']*[""']|[\d.]+)\s*,[^;{}]*\)\s*(?=;|}|$)|(?:^|[;{}=])\s*(?<open>\()\s*[""'][^""']*[""']\s*\)\s*\.\s*(?<member>value|display|readonly|required|hidden|fillColor|textColor|setFocus|isBoxChecked|checkThisBox)\b|\b(?<new>new)\s*(?<open>\())")]
    private static partial Regex NamelessCall();

    /// <param name="scripts">Every script of the file.</param>
    /// <param name="fields">The full names of the form's fields and of the groups they are in.</param>
    internal static IEnumerable<BrokenText> Find(IReadOnlyList<Script> scripts, IReadOnlySet<string> fields, CancellationToken cancellationToken)
    {
        // The same script often stands in hundreds of fields.
        var each = scripts.DistinctBy(script => script.Source).ToList();
        var code = each.Select(script => WithoutTexts(script.Source)).ToList();
        var declared = code.SelectMany(text => Declaration().Matches(text))
            .Select(match => match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value).ToHashSet(StringComparer.Ordinal);
        var used = new Lazy<List<string>>(() => code.SelectMany(text => Identifier().Matches(text)).Select(match => match.Value)
            .Where(name => name.Length >= BrokenText.MinWordLength && !declared.Contains(name) && !ScriptNames.IsKnown(name))
            .Distinct(StringComparer.Ordinal).Take(50).ToList());

        for (var i = 0; i < each.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Acrobat also reads XML inside scripts, where @ names an attribute.
            var error = JsEngine.SyntaxErrorAt(each[i].Source) is { } place && !(place < code[i].Length && code[i][place] == '@') ? place : (int?)null;
            if (error is { } at)
                yield return Unreadable(each[i], code[i], at, used);
            foreach (var found in NamelessCalls(each[i], code[i]))
                yield return found;
            foreach (var found in AlmostKnownNames(each[i], code[i], declared, error))
                yield return found;
            foreach (var found in AlmostFields(each[i], fields))
                yield return found;
        }
    }

    /// <summary>The script with its texts and comments blanked, each character still in its place.</summary>
    private static string WithoutTexts(string source) =>
        StringOrComment().Replace(source, match => match.Value[0] == '/' ? new string(' ', match.Length)
            : match.Value[0] + new string(' ', match.Length - 2) + match.Value[0]);

    // ── What is no longer JavaScript ──────────────────────────────────

    private static BrokenText Unreadable(Script script, string code, int at, Lazy<List<string>> used)
    {
        const string noLongerRead = "it is no longer JavaScript";
        if (script.Source.Length > MaxLengthToMend) return Report(at, noLongerRead, []);

        var before = code[..at].TrimEnd();
        if (before.EndsWith('.') && Mends(before.Length, "", "name"))
        {
            var owner = Identifier().Matches(before[..^1]).LastOrDefault() is { } last && last.Index + last.Length == before.Length - 1 ? last.Value : "";
            var isCall = code.AsSpan(before.Length).TrimStart().StartsWith("(", StringComparison.Ordinal);
            var members = ScriptNames.MembersOf(owner) ?? (owner == "this" ? ScriptNames.Document : isCall ? ScriptNames.FieldAndValue : ScriptNames.FieldProperties);
            return Report(before.Length, "a name is missing after the period", [.. members]);
        }

        if (Identifier().Matches(before).LastOrDefault() is { } word && word.Index + word.Length == before.Length)
        {
            // "var  = 5" or "new ()": a name is missing.
            if (word.Value is "var" or "function" && used.Value.Where(name => Mends(at, "", name)).ToList() is { Count: > 0 } names)
                return Report(at, "the scripts use this name and nothing makes it", names);
            if (word.Value == "new" && ScriptNames.Constructors.Where(name => Mends(at, "", name)).ToList() is { Count: > 0 } types)
                return Report(at, "JavaScript can make these", types);
        }

        // Part of a word is left, just before the place where reading stops or at it.
        var block = code.AsSpan(0, Math.Max(0, before.Length - 1)).LastIndexOfAny(";{}") + 1;
        var nearby = Identifier().Matches(code).Where(match => match.Index <= at && match.Index + match.Length >= before.Length).ToList();
        foreach (var left in nearby.Concat(Identifier().Matches(before, block)))
        {
            var words = ScriptNames.Keywords
                .Where(keyword => BrokenText.MissingPart(left.Value, keyword) != null && Mends(left.Index, left.Value, keyword)).ToList();
            if (words.Count > 0)
                return Report(left.Index, $"\"{left.Value}\" may be left of {string.Join(" or ", words)}",
                    words.Select(keyword => BrokenText.MissingPart(left.Value, keyword)!.Value.Word).ToList());
        }

        if (nearby.Any(match => match.Index == at && match.Value is "catch" or "finally")) return Report(at, "only try goes with it", ["try"]);

        // A whole word is gone: where reading stops, before the word there, or where the statement starts.
        var statement = code.AsSpan(0, Math.Max(0, before.Length - 1)).LastIndexOfAny(";{}\r\n") + 1;
        var places = nearby.Select(match => match.Index).Prepend(at).Append(statement).Append(block).Distinct();
        foreach (var place in places)
        {
            var words = ScriptNames.Keywords.Where(keyword => keyword.Length >= BrokenText.MinWordLength && Mends(place, "", keyword)).ToList();
            if (words.Count > 0) return Report(place, "it reads as JavaScript again with one of these", words);
        }
        return Report(at, noLongerRead, []);

        BrokenText Report(int place, string reason, IReadOnlyList<string> words) =>
            new("script", script.PageNumber, BrokenText.Around(script.Source, place), reason, words);

        // Reading gets past the place: the same word can be cut out further down as well.
        bool Mends(int place, string left, string whole)
        {
            var mended = $"{script.Source[..place]}{(left.Length == 0 ? $" {whole} " : whole)}{script.Source[(place + left.Length)..]}";
            var grown = mended.Length - script.Source.Length;
            return JsEngine.SyntaxErrorAt(mended) is not { } next || next > at + grown + 1;
        }
    }

    /// <summary>Calls that lost the name before the parenthesis. JavaScript still reads them, and they do nothing.</summary>
    private static IEnumerable<BrokenText> NamelessCalls(Script script, string code)
    {
        foreach (Match call in NamelessCall().Matches(code))
        {
            var isField = call.Groups["member"].Success;
            yield return new BrokenText("script", script.PageNumber, BrokenText.Around(script.Source, call.Groups["open"].Index),
                "a name is missing before the parenthesis", call.Groups["new"].Success ? ScriptNames.Constructors : isField ? ["getField"] : ScriptNames.Functions.Except(ScriptNames.Constructors).ToList());
        }
    }

    // ── What is almost a name JavaScript or Acrobat has ───────────────

    private static IEnumerable<BrokenText> AlmostKnownNames(Script script, string code, HashSet<string> declared, int? error)
    {
        foreach (Match member in Member().Matches(code))
        {
            var name = member.Groups["name"];
            var known = ScriptNames.MembersOf(member.Groups["object"].Value) ?? (member.Groups["call"].Success ? ScriptNames.AnyMethod : null);
            if (known == null || declared.Contains(name.Value) || ScriptNames.IsKnown(name.Value)) continue;
            if (Almost(name, known) is { } found) yield return found;
        }
        foreach (Match call in Call().Matches(code))
        {
            var name = call.Groups["name"];
            if (!declared.Contains(name.Value) && !ScriptNames.IsKnown(name.Value) && Almost(name, ScriptNames.Functions) is { } found)
                yield return found;
        }

        BrokenText? Almost(Group name, IReadOnlyCollection<string> known)
        {
            if (error is { } at && Math.Abs(name.Index - at) <= name.Length + 1) return null; // reported already
            var whole = known.Where(candidate => BrokenText.MissingPart(name.Value, candidate) != null).ToList();
            if (whole.Count == 0) return null;
            var parts = whole.Select(candidate => BrokenText.MissingPart(name.Value, candidate)!.Value).ToList();
            return new BrokenText("script", script.PageNumber, BrokenText.Around(script.Source, name.Index + parts[0].At),
                $"nothing is called {name.Value}; it may be left of {string.Join(" or ", whole)}",
                parts.Select(part => part.Word).Distinct(StringComparer.Ordinal).ToList());
        }
    }

    // ── What is almost the name of a field ────────────────────────────

    private static IEnumerable<BrokenText> AlmostFields(Script script, IReadOnlySet<string> fields)
    {
        if (fields.Count == 0) yield break;
        foreach (Match call in FieldCall().Matches(script.Source))
        {
            var name = call.Groups[2];
            if (fields.Contains(name.Value)) continue;
            foreach (var field in fields)
            {
                if (BrokenText.MissingPart(name.Value, field) is { } inScript)
                    yield return new BrokenText("script", script.PageNumber, BrokenText.Around(script.Source, name.Index + inScript.At),
                        $"no field has this name; one is called \"{field}\"", [inScript.Word]);
                else if (BrokenText.MissingPart(field, name.Value) is { } inField)
                    yield return new BrokenText("field name", 0, BrokenText.Around(field, inField.At),
                        $"a script asks for \"{name.Value}\", which no field is called", [inField.Word]);
            }
        }
    }
}
