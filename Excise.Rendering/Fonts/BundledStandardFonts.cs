using System.Text;
using SkiaSharp;

namespace Excise.Rendering.Fonts;

/// <summary>
/// The twelve Latin standard PDF fonts as a fallback (#2191): when a PDF does not
/// embed one and the operating system has no accepted match for its family (a
/// minimal Linux install often has none, and fontconfig then answers with a
/// generic sans), the renderer draws it from the Liberation fonts embedded in
/// Excise.Core instead. Liberation shares the advance widths of the standard fonts.
/// A system Helvetica, Arial, Times, Courier or their metric-compatible clones
/// stays first: those are closer in shape to what other viewers draw, and
/// Liberation Mono has no serifs where Courier has slabs. Symbol and ZapfDingbats
/// have no permissively licensed equivalent and are not bundled.
///
/// <para>Each typeface is loaded once per process and never disposed: callers
/// share it, and the renderer only disposes typefaces it loaded from a PDF's own
/// embedded font program.</para>
/// </summary>
internal static class BundledStandardFonts
{
    internal enum Family
    {
        Helvetica,
        Times,
        Courier,
    }

    // System families accepted as the standard font: the originals, their common
    // Windows/macOS equivalents and the metric-compatible clones Linux distributions
    // ship. Anything else the system returns (DejaVu, a generic sans) loses to the
    // bundled face.
    private static readonly string[][] AcceptedSystemFamilies =
    [
        ["Helvetica", "Arial", "Nimbus Sans", "Nimbus Sans L", "Liberation Sans", "Arimo", "TeX Gyre Heros", "FreeSans"],
        ["Times", "Times New Roman", "Nimbus Roman", "Nimbus Roman No9 L", "Liberation Serif", "Tinos", "TeX Gyre Termes", "FreeSerif"],
        ["Courier", "Courier New", "Nimbus Mono", "Nimbus Mono PS", "Nimbus Mono L", "Liberation Mono", "Cousine", "TeX Gyre Cursor", "FreeMono"],
    ];

    /// <summary>
    /// True when a system typeface named <paramref name="familyName"/> is an
    /// accepted stand-in for <paramref name="family"/>, so the bundled face is
    /// not needed.
    /// </summary>
    internal static bool IsAcceptedSystemMatch(Family family, string? familyName)
        => familyName != null
           && Array.Exists(AcceptedSystemFamilies[(int)family],
               accepted => string.Equals(accepted, familyName, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] FamilyFilePrefix = ["LiberationSans", "LiberationSerif", "LiberationMono"];
    private static readonly string[] StyleFileSuffix = ["Regular", "Bold", "Italic", "BoldItalic"];

    private static readonly SKTypeface?[] Typefaces = new SKTypeface?[12];
    private static readonly bool[] Attempted = new bool[12];

    /// <summary>
    /// The bundled face for <paramref name="family"/> in the requested style, or
    /// null when the resource cannot be loaded (the caller falls back to a system
    /// font).
    /// </summary>
    internal static SKTypeface? Get(Family family, bool bold, bool italic)
    {
        var style = (bold ? 1 : 0) + (italic ? 2 : 0);
        var index = (int)family * 4 + style;

        lock (FontManagerLock.Instance)
        {
            if (Attempted[index])
                return Typefaces[index];

            Attempted[index] = true;
            var resourceName = $"StandardFonts/{FamilyFilePrefix[(int)family]}-{StyleFileSuffix[style]}.ttf";
            using var stream = typeof(Excise.Core.Document.PdfDocument).Assembly.GetManifestResourceStream(resourceName);
            if (stream == null)
                return null;

            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            using var data = SKData.CreateCopy(buffer.ToArray());
            Typefaces[index] = SKTypeface.FromData(data);
            return Typefaces[index];
        }
    }

    /// <summary>
    /// True when <paramref name="typeface"/> has a glyph for every code point in
    /// <paramref name="codePoints"/>, ignoring controls, whitespace and private-use
    /// code points. A font whose encoding or /ToUnicode reaches characters the
    /// bundled face lacks (CJK, many symbols) keeps the system font, which usually
    /// covers them, rather than drawing missing-glyph boxes. Private use is
    /// ignored because no font agrees on it: MacRomanEncoding's Apple logo
    /// (U+F8FF) is the one MacRoman character Liberation lacks, and the standard
    /// Helvetica has no such glyph either.
    /// </summary>
    internal static bool Covers(SKTypeface typeface, IEnumerable<int> codePoints)
    {
        lock (FontManagerLock.Instance)
        {
            using var font = new SKFont(typeface, 12f);
            foreach (var codePoint in codePoints)
            {
                if (codePoint < 0x20 || codePoint == 0xFFFD || !Rune.IsValid(codePoint))
                    continue;
                var rune = new Rune(codePoint);
                if (Rune.IsControl(rune) || Rune.IsWhiteSpace(rune)
                    || Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.PrivateUse)
                    continue;
                if (font.GetGlyph(codePoint) == 0)
                    return false;
            }

            return true;
        }
    }
}
