using System.Text;
using System.Text.RegularExpressions;

namespace Excise.Core.Safety;

/// <summary>
/// Looks in a script for what attacks use. Most scripts in PDFs belong to forms, so a script by itself, or one
/// that sends a form when its button is clicked, says nothing.
/// </summary>
internal static partial class ScriptCheck
{
    /// <summary>
    /// The function or trick in <paramref name="script"/> that is known from attacks; null when there is none.
    /// The functions had flaws that let a PDF take over Adobe Reader, and forms don't use them this way.
    /// </summary>
    public static string? FindAttack(string script)
    {
        if (FlawedFunction().Match(script) is { Success: true } flawed)
            return flawed.Value.TrimEnd('(', ' ');
        if (HugeNumberFormat().IsMatch(script))
            return "util.printf";
        if (MachineCode().IsMatch(script))
            return "unescape";
        return HiddenCode().Match(script) is { Success: true } hidden ? hidden.Value.TrimEnd('(', ' ') : null;
    }

    /// <summary>
    /// What a script that runs without a click does outside the document; null when nothing. Functions it only
    /// defines are left out: forms define them for their buttons. So is a script that asks the person first, as
    /// the forms of the US tax office do before they open Adobe's page for a newer reader.
    /// </summary>
    public static string? FindActOutside(string script)
    {
        var runs = WithoutFunctions(script);
        if (AsksFirst().IsMatch(runs))
            return null;
        return ActOutside().Match(runs) is { Success: true } act ? act.Value.TrimEnd('(', ' ')
            : OpensAttachment().IsMatch(runs) ? "exportDataObject" : null;
    }

    [GeneratedRegex(@"\bCollab\s*\.\s*(collectEmailInfo|getIcon)\s*\(|\bspell\s*\.\s*customDictionaryOpen\s*\(|\bmedia\s*\.\s*newPlayer\s*\(\s*null|\bgetAnnots\s*\(\s*-\d", RegexOptions.CultureInvariant)]
    private static partial Regex FlawedFunction();

    [GeneratedRegex(@"\butil\s*\.\s*printf\s*\(\s*[""']%\d{4,}", RegexOptions.CultureInvariant)]
    private static partial Regex HugeNumberFormat();

    // Machine code written as characters: the usual filler, or a long run. Short runs are Asian text.
    [GeneratedRegex(@"%u(9090%u9090|0[cC]0[cC]%u0[cC]0[cC]|0[dD]0[dD]%u0[dD]0[dD])|(%u[0-9a-fA-F]{4}){200}", RegexOptions.CultureInvariant)]
    private static partial Regex MachineCode();

    [GeneratedRegex(@"\beval\s*\(\s*(unescape|String\s*\.\s*fromCharCode)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex HiddenCode();

    [GeneratedRegex(@"\b(launchURL|submitForm|getURL|mailMsg|mailDoc|mailForm|openDoc|importTextData|importDataObject|importAnFDF|importXFAData|SOAP\s*\.\s*(request|connect)|Net\s*\.\s*HTTP\s*\.\s*request|ADBC\s*\.\s*newConnection)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex ActOutside();

    [GeneratedRegex(@"(\bif\s*\(|=)\s*app\s*\.\s*alert\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex AsksFirst();

    [GeneratedRegex(@"\bexportDataObject\s*\([^)]{0,500}\bnLaunch\s*:\s*[""']?[12]", RegexOptions.CultureInvariant)]
    private static partial Regex OpensAttachment();

    /// <summary>
    /// The script without comments and without the functions it declares. A function that is called where it is
    /// written, <c>(function () { … })()</c>, stays.
    /// </summary>
    internal static string WithoutFunctions(string script)
    {
        var kept = new StringBuilder(script.Length);
        var functionDepth = 0; // the depth of the braces around the function being left out; 0 for none
        var depth = 0;
        var isFunctionNext = false;
        for (var i = 0; i < script.Length; i++)
        {
            var c = script[i];
            if (c == '/' && i + 1 < script.Length && script[i + 1] is '/' or '*')
            {
                var isLine = script[i + 1] == '/';
                var end = isLine ? script.AsSpan(i + 2).IndexOfAny('\r', '\n') : script.IndexOf("*/", i + 2, StringComparison.Ordinal) - (i + 2);
                if (end < 0)
                    break;
                i += 2 + end + (isLine ? 0 : 1);
                c = ' ';
            }
            else if (c is '"' or '\'')
            {
                var start = i;
                for (i++; i < script.Length && script[i] != c && script[i] is not ('\r' or '\n'); i++)
                    if (script[i] == '\\')
                        i++;
                if (functionDepth == 0)
                    kept.Append(script, start, Math.Min(i + 1, script.Length) - start);
                continue;
            }
            else if (c == 'f' && functionDepth == 0 && IsFunctionAt(script, i) && !IsCalledInPlace(script, i))
            {
                isFunctionNext = true;
            }
            else if (c == '{')
            {
                depth++;
                if (isFunctionNext)
                {
                    functionDepth = depth;
                    isFunctionNext = false;
                }
            }
            else if (c == '}')
            {
                if (depth == functionDepth)
                    functionDepth = 0;
                depth = Math.Max(0, depth - 1);
            }
            if (functionDepth == 0)
                kept.Append(c);
        }
        return kept.ToString();
    }

    private static bool IsFunctionAt(string script, int i) =>
        string.CompareOrdinal(script, i, "function", 0, 8) == 0
        && (i == 0 || !IsNamePart(script[i - 1]))
        && (i + 8 >= script.Length || !IsNamePart(script[i + 8]));

    private static bool IsNamePart(char c) => char.IsLetterOrDigit(c) || c is '_' or '$';

    private static bool IsCalledInPlace(string script, int i)
    {
        while (i > 0 && char.IsWhiteSpace(script[i - 1]))
            i--;
        return i > 0 && script[i - 1] is '(' or '!' or '+' or '~' or '-' && (i < 2 || !IsNamePart(script[i - 2]));
    }
}
