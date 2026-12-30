using System.Runtime.CompilerServices;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// Decides whether a CIDFont's <c>/CIDToGIDMap</c> stream selects its glyphs.
/// The renderer and text extraction both ask here, so they cannot drift (#2232).
///
/// ISO 32000-2 §9.7.4.2 defines the map for CIDFontType2 only. A CIDFontType0
/// whose program is a CID-keyed CFF (Top DICT has <c>ROS</c>) maps CIDs through
/// its own charset, and a map on it is ignored (#515). A CIDFontType0 whose
/// program is a non-CID-keyed CFF (bare <c>/Type1C</c> or inside OpenType) has
/// no charset of CIDs: its CIDs can only be glyph indices, and a map stream on
/// it is honoured. MuPDF applies the stream to every CIDFont and poppler draws
/// and extracts such fonts through it, so text in LibreOffice signature
/// appearances (Identity CIDs through a remapping stream) reads correctly.
/// Anything this cannot classify (no program, a parse failure) keeps the
/// CIDFontType0 default: the map is ignored.
/// </summary>
internal static class CidToGidMapPolicy
{
    private static readonly ConditionalWeakTable<PdfStream, StrongBox<bool>> NonCidKeyedCache = new();

    /// <summary>
    /// True when <paramref name="cidFont"/>'s <c>/CIDToGIDMap</c>, if it is a
    /// stream, maps CIDs to glyph indices of the embedded program.
    /// </summary>
    public static bool StreamMapApplies(PdfDictionary cidFont, Func<PdfObject, PdfObject> resolve)
    {
        ArgumentNullException.ThrowIfNull(cidFont);
        ArgumentNullException.ThrowIfNull(resolve);

        if (cidFont.ResolveName(resolve, "Subtype") != "CIDFontType0")
            return true;

        if (resolve(cidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) is not PdfDictionary descriptor
            || resolve(descriptor.GetOptional("FontFile3") ?? PdfNull.Instance) is not PdfStream program)
            return false;

        return NonCidKeyedCache.GetValue(program, static p => new StrongBox<bool>(IsNonCidKeyedCff(p))).Value;
    }

    /// <summary>
    /// Reads <c>/CIDToGIDMap</c> when <see cref="StreamMapApplies"/> says it
    /// governs glyph selection: two big-endian bytes per CID. Null for
    /// <c>/Identity</c>, an absent entry, or a map the policy ignores. A stream
    /// that cannot be decoded throws, so a caller can report it.
    /// </summary>
    public static ushort[]? ReadApplicableStreamMap(PdfDictionary cidFont, Func<PdfObject, PdfObject> resolve)
    {
        ArgumentNullException.ThrowIfNull(cidFont);
        ArgumentNullException.ThrowIfNull(resolve);

        if (cidFont.GetOptional("CIDToGIDMap") is not { } entry
            || resolve(entry) is not PdfStream stream
            || !StreamMapApplies(cidFont, resolve))
            return null;

        var data = stream.DecodedData;
        var map = new ushort[data.Length / 2];
        for (int i = 0; i < map.Length; i++)
            map[i] = (ushort)((data[i * 2] << 8) | data[i * 2 + 1]);
        return map;
    }

    /// <summary>
    /// <see cref="ReadApplicableStreamMap"/> for consumers that must agree on
    /// an unreadable stream: it reads as identity (CID = GID), as the renderer
    /// draws it. Returns false, with a null map, when the stream could not be
    /// decoded, so the caller can report it (#2261).
    /// </summary>
    public static bool TryReadApplicableStreamMap(
        PdfDictionary cidFont, Func<PdfObject, PdfObject> resolve, out ushort[]? map)
    {
        try
        {
            map = ReadApplicableStreamMap(cidFont, resolve);
            return true;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not ArgumentNullException)
        {
            map = null;
            return false;
        }
    }

    private static bool IsNonCidKeyedCff(PdfStream program)
    {
        try
        {
            var bytes = program.DecodedData;
            var cff = bytes.Length >= 4 && bytes[0] == 'O' && bytes[1] == 'T' && bytes[2] == 'T' && bytes[3] == 'O'
                ? SfntTables.Read(bytes).Copy("CFF ")
                : bytes;
            return cff != null && CffParser.Parse(cff) is { IsCidKeyed: false };
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // An unreadable program cannot be shown to be non-CID-keyed.
            return false;
        }
    }
}
