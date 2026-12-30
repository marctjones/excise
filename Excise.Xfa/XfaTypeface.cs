using Excise.Core.Graphics;
using static Excise.Core.Fonts.StandardFontFaces;

namespace Excise.Core.Xfa;

/// <summary>
/// What excise knows about a typeface that forms name and don't carry (Myriad Pro, Minion Pro, Arial): one row for
/// each part of a name in <see cref="Known"/>. The first row that has what is asked for counts, so a longer or
/// rarer name comes before the one it contains.
/// </summary>
/// <param name="Name">What the typeface's name contains, in lower case.</param>
/// <param name="StandIn">The base-14 family it is drawn with; null when the row says nothing about it.</param>
/// <param name="Lines">Its typographic descent and the height of a line, in ems; null when not known.</param>
/// <param name="SameWidths">The names, in full, whose letters are as wide as the stand-in's.</param>
internal sealed record XfaTypeface(string Name, Family? StandIn = null, (double Descent, double Extent)? Lines = null, params string[] SameWidths)
{
    private static readonly XfaTypeface Courier = new("courier", Family.Courier, (0.19, 1.133), "courier", "courier new");
    private static readonly XfaTypeface Times = new("times", Family.Times, (0.216, 1.107), "times", "times new roman");
    private static readonly XfaTypeface Arial = new("arial", Family.Helvetica, (0.212, 1.117), "arial");

    /// <summary>The one typeface whose own widths excise has (<see cref="XfaMyriadWidths"/>).</summary>
    private static readonly XfaTypeface Myriad = new("myriad", Lines: (0.25, 1));

    private static readonly XfaTypeface[] Known =
    [
        Courier,
        new("mono", Family.Courier), new("consol", Family.Courier), new("ocr", Family.Courier), new("letter gothic", Family.Courier),
        Times,
        new("minion", Family.Times, (0.27, 1)), new("garamond", Family.Times), new("georgia", Family.Times),
        new("palatino", Family.Times), new("antiqua", Family.Times), new("cambria", Family.Times),
        new("baskerville", Family.Times), new("century", Family.Times),
        Myriad, new("calibri", Lines: (0.25, 1)), new("source sans", Lines: (0.25, 1)), new("tahoma", Lines: (0.207, 1.207)), Arial,
        new("helvetica", SameWidths: "helvetica"),
        // "Sans serif" is not a serif.
        new("sans", Family.Helvetica), new("serif", Family.Times),
    ];

    public static bool IsMyriad(string typeface) => typeface.Contains(Myriad.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>The base-14 font it is drawn with has letters of the same width.</summary>
    public static bool HasStandInsWidths(string typeface)
    {
        var name = typeface.Trim().ToLowerInvariant();
        return Known.Any(known => known.SameWidths.Contains(name));
    }

    /// <summary>The base-14 font that draws it: its family is the most that base-14 can honour.</summary>
    public static string BaseFontName(string typeface, bool bold, bool italic)
    {
        var name = typeface.ToLowerInvariant();
        if (name.Contains("symbol", StringComparison.Ordinal))
            return PdfFont.StandardFonts.Symbol;
        if (name.Contains("dingbat", StringComparison.Ordinal) || name.Contains("wingding", StringComparison.Ordinal))
            return PdfFont.StandardFonts.ZapfDingbats;
        return Fonts.StandardFontFaces.Name(StandInFor(name), bold, italic);
    }

    /// <summary>
    /// Its typographic descent, which is what Designer draws with, and the height of a line, both in ems; null when
    /// only the stand-in's are known.
    /// </summary>
    public static (double Descent, double Extent)? LinesOf(string typeface)
    {
        var name = typeface.ToLowerInvariant();
        foreach (var known in Known)
        {
            if (known.Lines != null && name.Contains(known.Name, StringComparison.Ordinal))
                return known.Lines;
        }
        return null;
    }

    /// <summary>The same for the typeface that stands in for it.</summary>
    public static (double Descent, double Extent) StandInsLinesOf(string typeface) => BaseFontName(typeface, bold: false, italic: false) switch
    {
        PdfFont.StandardFonts.Courier => Courier.Lines!.Value,
        PdfFont.StandardFonts.TimesRoman => Times.Lines!.Value,
        // Symbol and dingbats too.
        _ => Arial.Lines!.Value,
    };

    private static Family StandInFor(string lowerCaseName)
    {
        foreach (var known in Known)
        {
            if (known.StandIn is { } family && lowerCaseName.Contains(known.Name, StringComparison.Ordinal))
                return family;
        }
        return Family.Helvetica;
    }
}
