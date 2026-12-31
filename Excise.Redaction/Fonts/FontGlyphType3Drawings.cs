using System.Linq;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Drawings;

namespace Excise.Redaction.Fonts;

/// <summary>
/// #2944: a Type3 glyph procedure can draw a picture, a form or text in another font, which all live outside it. When
/// the procedure goes, so must the entry in the font's /Resources that only it used. The letters of the other font
/// follow in the next pass of the scrub, once nothing draws them.
/// </summary>
internal static class FontGlyphType3Drawings
{
    /// <summary>A Type3 procedure that draws an XObject or shows text: what it draws lives outside it.</summary>
    private static readonly System.Text.RegularExpressions.Regex OutsideDrawing =
        new(@"/[^\s/]+\s+(Do|[-+0-9.]+\s+Tf)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Entries to take out of /XObject dictionaries.</summary>
    /// <param name="DrawsElsewhere">Whether a removed procedure drew anything outside itself.</param>
    internal sealed record Cut(IReadOnlyList<(PdfDictionary Font, PdfDictionary XObjects, string Name)> Entries, bool DrawsElsewhere);

    /// <summary>
    /// What goes with the <paramref name="removed"/> procedures of <paramref name="procs"/>, or null and a refusal
    /// where it can't be told that nothing else uses it.
    /// </summary>
    internal static Cut? Plan(PdfDocument document, PdfDictionary procs, IReadOnlySet<string> removed, List<FontGlyphInfo> users, out string? refusal)
    {
        refusal = null;
        var (drawsElsewhere, unreadable) = (false, false);
        var (gone, stays) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
        foreach (var (name, value) in procs)
        {
            if (document.Resolve(value) is not PdfStream proc) continue;
            var goes = removed.Contains(name.Value);
            if (!FontGlyphSupport.Decoded(proc, out var data))
            {
                if (goes) return Refuse(out refusal);
                unreadable = true;
                continue;
            }
            if (goes && OutsideDrawing.IsMatch(System.Text.Encoding.Latin1.GetString(data))) drawsElsewhere = true;
            (goes ? gone : stays).UnionWith(UndrawnXObjectPruner.DoOperandNames(data));
        }
        gone.ExceptWith(stays);

        var entries = new List<(PdfDictionary, PdfDictionary, string)>();
        if (gone.Count == 0) return new Cut(entries, drawsElsewhere);
        if (unreadable) return Refuse(out refusal);
        var reachable = RedactionObjectGraph.ReachableDictionaries(document);
        foreach (var font in users.Select(u => u.Font))
        {
            if (Entry(font, "Resources") is not { } resources)
            {
                refusal = "one of its Type3 glyph procedures draws a picture that is listed outside the font";
                return null;
            }
            if (Entry(resources, "XObject") is not { } xobjects) continue;
            if (reachable.Any(d => ReferenceEquals(Entry(d, "XObject"), xobjects) && !ReferenceEquals(d, resources)
                || ReferenceEquals(Entry(d, "Resources"), resources) && !users.Any(u => ReferenceEquals(u.Font, d))))
            {
                refusal = "one of its Type3 glyph procedures draws a picture from a list that it shares";
                return null;
            }
            entries.AddRange(gone.Where(xobjects.ContainsKey).Select(name => (font, xobjects, name)));
        }
        return new Cut(entries, drawsElsewhere);

        static Cut? Refuse(out string refusal)
        {
            refusal = "one of its Type3 glyph procedures could not be decoded";
            return null;
        }

        PdfDictionary? Entry(PdfDictionary dict, string key) =>
            dict.GetOptional(key) is { } value ? RedactionObjectGraph.Resolve(document, value) as PdfDictionary : null;
    }

    internal static void Commit(PdfDocument document, Cut cut)
    {
        foreach (var (font, xobjects, name) in cut.Entries)
        {
            xobjects.Remove(name);
            FontGlyphSupport.Register(document, xobjects);
            if (document.Resolve(font.GetOptional("Resources")!) is PdfDictionary resources) FontGlyphSupport.Register(document, resources);
            FontGlyphSupport.Register(document, font);
        }
    }
}
