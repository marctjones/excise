using System.Linq;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>Helpers every font-glyph carrier edit shares.</summary>
internal static class FontGlyphSupport
{
internal static string? SharedCarrierRefusal(List<FontGlyphInfo> users, bool usedByFieldFont, string carrier) =>
    usedByFieldFont ? $"a form field's font shares its {carrier}"
    : users.Select(u => u.Refusal ?? (u.Uncertain ? "a stream that may draw with it could not be read" : null)).FirstOrDefault(r => r != null);

internal static PdfStream? CidSetOf(PdfDocument document, FontGlyphInfo font) =>
    font.CidFont != null
    && document.Resolve(font.CidFont.GetOptional("FontDescriptor") ?? PdfNull.Instance) is PdfDictionary descriptor
        ? document.Resolve(descriptor.GetOptional("CIDSet") ?? PdfNull.Instance) as PdfStream
        : null;

internal static void RefuseUsers(List<FontGlyphInfo> users, List<FontGlyphInfo> plans, Dictionary<FontGlyphInfo, string> refused, string why)
{
    foreach (var u in users)
        if (plans.Contains(u) && !refused.ContainsKey(u))
            refused[u] = why;
}

internal static void Register(PdfDocument document, PdfDictionary obj)
{
    if (obj.ObjectNumber is { } n) document.ReplaceIndirectObject(n, obj);
}

internal static bool IsInFieldText(string? unicode, HashSet<int> fieldText)
{
    if (string.IsNullOrEmpty(unicode)) return true;
    for (var i = 0; i < unicode.Length; i++)
    {
        var cp = char.IsHighSurrogate(unicode[i]) && i + 1 < unicode.Length && char.IsLowSurrogate(unicode[i + 1])
            ? char.ConvertToUtf32(unicode[i], unicode[++i]) : unicode[i];
        if (fieldText.Contains(cp)) return true;
    }
    return false;
}

internal static PdfDictionary? Current(PdfDocument document, object key, FontGlyphUsage before, FontGlyphUsage after)
{
    if (key is int number) return document.GetObject(number) as PdfDictionary;
    return key as PdfDictionary ?? after.Fonts.GetValueOrDefault(key)?.Font ?? before.Fonts.GetValueOrDefault(key)?.Font;
}

internal static bool Decoded(PdfStream stream, out byte[] data)
{
    data = Array.Empty<byte>();
    if (stream.IsFiltered && !stream.TryEnsureDecoded()) return false;
    data = stream.DecodedData;
    return true;
}


internal static readonly string[] FontFileKeys = { "FontFile", "FontFile2", "FontFile3" };

internal static bool HasOtherProgram(PdfDocument document, PdfDictionary descriptor) =>
    FontFileKeys.Any(k => document.Resolve(descriptor.GetOptional(k) ?? PdfNull.Instance) is PdfStream);


internal static int? IntOf(PdfDocument document, PdfDictionary dict, string key) =>
    document.Resolve(dict.GetOptional(key) ?? PdfNull.Instance).TryGetNumber(out var n) && n is >= 0 and <= int.MaxValue ? (int)n : null;
}
