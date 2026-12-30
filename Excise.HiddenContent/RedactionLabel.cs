using System.Text.RegularExpressions;

namespace Excise.Core.Redaction;

/// <summary>
/// The labels people print on a redaction to say why it is there: a FOIA exemption such as "(b)(6)", the section of a
/// law, or a word such as "REDACTED". A label is drawn on the box on purpose, so it is no text that was left behind (#3011).
/// Any other readable text on a box still is.
/// </summary>
internal static class RedactionLabel
{
    /// <summary>Longer text is not a label.</summary>
    private const int MostCharacters = 120;

    // Without spaces, because programs differ in where they put them: "(b) (6)" and "(b)(6)".
    private static readonly string[] Labels =
    [
        @"\(?b\)?\(?[1-9]\)?(\(?[a-f]\)?)?",                               // FOIA: (b)(6), (b)(7)(C), b7E
        @"\(?j\)?\(?2\)?", @"\(?k\)?\(?[1-7]\)?", @"\(d\)\(5\)",           // Privacy Act
        @"(foia)?ex(emption|empt|\.)?s?\(?b?\)?\(?[1-9]\)?(\(?[a-f]\)?)?", // Exemption 6, Ex. 7(C)
        @"(e\.?o\.?\d{5},?)?(sec(tion|\.)?|§)?1\.4\(?[a-h]\)?",            // classified: 1.4(c)
        @"(e\.?o\.?\d{5},?)?(sec(tion|\.)?|§)?3\.[35]\(?[a-h]\)?(\([1-9]\))?",
        @"\d{1,2}u\.?s\.?c\.?(§+|sec(tion|\.)?)?\d{1,5}[a-z]?(\([a-z0-9]{1,3}\))*",
        @"art(icle|\.)?\d{1,2}(\([a-z0-9]{1,3}\))+",                       // Regulation 1049/2001: Article 4(1)(a)
        "redact(ed|ion)", "(filed)?(under)?seal(ed)?", "withheld", "privileged", "confidential", "attorney-?clientprivileged?",
        "(attorney)?workproduct", "(non|not)-?responsive", "outofscope", "pii", "personalinformation", "personalprivacy",
    ];

    private static readonly Regex OnlyLabels = new(
        $@"^\[?({string.Join('|', Labels)})(([,;/&|+:\-–—]|and)*({string.Join('|', Labels)}))*(-\d{{1,2}})?[\].]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking);

    internal static bool Is(string text) =>
        text.Length <= MostCharacters && OnlyLabels.IsMatch(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
}
