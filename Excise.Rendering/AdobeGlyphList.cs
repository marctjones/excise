using System.Globalization;
using Excise.Core.Fonts;

namespace Excise.Rendering;

/// <summary>
/// <c>char</c> adapters over the rule text extraction reads glyph names by,
/// <see cref="GlyphNames"/> and its table, so the renderer cannot draw a glyph
/// extraction reads differently (#1831, #2900).
/// A name whose Unicode value is not one UTF-16 unit (a ligature decoded to
/// "fi", a supplementary-plane code point) resolves to nothing here.
/// </summary>
internal static class AdobeGlyphList
{
    /// <summary>Reverse lookup: Unicode → glyph name.</summary>
    /// <remarks>
    /// Falls back to the Adobe "uniXXXX" convention (AGL §D.1) for any BMP
    /// codepoint not in the named-glyph table. Subsetted CFF programs emitted
    /// by tools like XEP follow that convention internally, so the synthetic
    /// name is what we need to look up the glyph in the CFF charset.
    /// </remarks>
    public static bool TryGetName(char unicode, out string glyphName)
    {
        glyphName = Excise.Core.Fonts.AdobeGlyphList.ToGlyphName(unicode)
            ?? (unicode >= 0x20 ? "uni" + ((int)unicode).ToString("X4", CultureInfo.InvariantCulture) : string.Empty);
        return glyphName.Length > 0;
    }

    /// <summary>The character a glyph name stands for.</summary>
    public static bool TryGet(string glyphName, out char unicode)
    {
        if (GlyphNames.ToUnicode(glyphName) is { Length: 1 } character)
        {
            unicode = character[0];
            return true;
        }

        unicode = '\0';
        return false;
    }
}
