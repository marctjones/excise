using System.Text.RegularExpressions;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction.Recovery;

/// <summary>What release offices write on a page: labels in place of removed text, and stamps in the margins.</summary>
internal static partial class RemovedTextLabel
{
    /// <summary>Stamps, release numbers and page numbers sit this close to the top and bottom edge, in points.</summary>
    private const double StampMargin = 72;

    public static bool Matches(string word) => Label().IsMatch(word);

    public static bool IsInStampMargin(PdfRectangle place, PdfRectangle page) =>
        place.Bottom > page.Top - StampMargin || place.Top < page.Bottom + StampMargin;

    /// <summary>REDACTED, a FOIA exemption such as (b)(6) or b7E, a row of X, or a row of blocks.</summary>
    [GeneratedRegex(@"^\W*(redacted|deleted|withheld|(\(?b\)?\s*(\(?7\)?\(?[A-F]\)?|\(?\d\)?(\([A-Z]\))?)[,;/]?)+|x{3,}|\*{3,}|[█■▇▓]+)\W*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Label();
}
