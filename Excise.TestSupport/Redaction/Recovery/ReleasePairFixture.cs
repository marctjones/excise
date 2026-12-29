using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Excise.Core.Redaction.Recovery;

namespace Excise.TestSupport.Redaction.Recovery;

/// <summary>How a made-up release hides its words.</summary>
internal enum HidingStyle
{
    /// <summary>The words are gone and a black box is drawn there.</summary>
    Box,

    /// <summary>The words are gone and nothing is drawn.</summary>
    Hole,

    /// <summary>The words are gone and "(b)(6)" is written there.</summary>
    Label,

    /// <summary>The words are gone and the rest of the line moved up to close the gap.</summary>
    ClosedUp,
}

/// <summary>
/// Made-up releases of one document with known answers. In the text, <c>{1:words}</c> is hidden in release 1 and
/// <c>{2:words}</c> in release 2. Each word is placed by itself, so hiding one moves nothing.
/// </summary>
internal static partial class ReleasePairFixture
{
    private const double Size = 11;
    private const string Font = "Helvetica";

    /// <summary>A memo with two names, a place and a date that one or the other release hides.</summary>
    public static readonly string[] Memo =
    [
        "MEMORANDUM ON THE HARBOUR CONTRACT",
        "The committee met on Tuesday to hear evidence about the harbour contract.",
        "The first witness, {1:Harper Lindqvist}, described how the tender was opened.",
        "She said that {2:Olena Marsh} had asked for the sealed envelopes twice.",
        "Both of them were seen in {1:Port Ellery} during the second week of March.",
        "No other member of the board raised a concern at the time.",
        "The chair thanked everyone and closed the meeting shortly after noon.",
        "A further hearing is planned once the accounts have been examined.",
    ];

    /// <summary>One page of <paramref name="lines"/> as this release shows it.</summary>
    /// <param name="stamp">A line at the foot of the page, as release offices add.</param>
    /// <param name="scale">Size of the page's content, for a release that was printed to fit.</param>
    public static string Page(
        IReadOnlyList<string> lines, int release, HidingStyle style = HidingStyle.Box, string? stamp = null,
        double shiftX = 0, double shiftY = 0, double scale = 1, bool lastLineFirst = false)
    {
        var drawn = new List<string>();
        for (var i = 0; i < lines.Count; i++) drawn.Add(Line(lines[i], 660 - 20 * i, release, style));
        if (lastLineFirst) drawn.Reverse();
        var content = new StringBuilder();
        content.Append(CultureInfo.InvariantCulture, $"q {scale} 0 0 {scale} {shiftX} {shiftY} cm\n");
        content.AppendJoin("", drawn).Append("Q\n");
        if (stamp != null) content.Append(CultureInfo.InvariantCulture, $"BT /F1 8 Tf 400 30 Td ({Escape(stamp)}) Tj ET\n");
        return content.ToString();
    }

    public static byte[] Pdf(params string[] pages)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{4 + 2 * i} 0 R"))}] /Count {pages.Length} >>",
            $"<< /Type /Font /Subtype /Type1 /BaseFont /{Font} /Encoding /WinAnsiEncoding >>",
        };
        for (var i = 0; i < pages.Length; i++)
        {
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> "
                + $"/Contents {5 + 2 * i} 0 R >>");
            objects.Add(RawPdf.Stream(pages[i]));
        }
        return RawPdf.FromObjects(objects);
    }

    private static string Line(string line, double y, int release, HidingStyle style)
    {
        var content = new StringBuilder();
        double x = 72;
        foreach (Match part in Part().Matches(line))
        {
            var hidden = part.Groups["release"].Value == release.ToString(CultureInfo.InvariantCulture);
            var text = part.Groups["release"].Success ? part.Groups["text"].Value : part.Value;
            var start = x;
            foreach (Match piece in Piece().Matches(text))
            {
                if (!hidden && piece.Value != " ") content.Append(Show(piece.Value, x, y));
                x += Width(piece.Value);
            }
            if (!hidden) continue;
            if (style == HidingStyle.ClosedUp)
                x = start;
            else if (style == HidingStyle.Box)
                content.Append(CultureInfo.InvariantCulture, $"0 0 0 rg {start - 1:F2} {y - 3:F2} {x - start + 2:F2} 13 re f\n");
            else if (style == HidingStyle.Label)
                content.Append(Show("(b)(6)", start, y));
        }
        return content.ToString();
    }

    private static string Show(string text, double x, double y) => string.Create(CultureInfo.InvariantCulture,
        $"0 0 0 rg BT /F1 {Size} Tf {x:F3} {y:F3} Td ({Escape(text)}) Tj ET\n");

    private static double Width(string text) => RedactionFitAnalyzer.MeasureWidth(text, Font, Size);

    private static string Escape(string text) => text.Replace("(", "\\(").Replace(")", "\\)");

    [GeneratedRegex(@"\{(?<release>\d):(?<text>[^}]*)\}|[^{]+")]
    private static partial Regex Part();

    [GeneratedRegex(@" |[^ ]+")]
    private static partial Regex Piece();
}
