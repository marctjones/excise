using Excise.Objects;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Parser for PDF action dictionaries (ISO 32000-2:2020 §12.6) reached from
/// /Catalog/OpenAction, /Catalog/AA, a page's /AA, and /Catalog/Names/JavaScript.
/// Read-only: builds a <see cref="PdfAction"/> model and never executes anything.
/// </summary>
internal static class PdfActionParser
{
    /// <summary>
    /// Chains longer than this are truncated rather than followed further —
    /// generous enough for any legitimate /Next chain, small enough that a
    /// crafted or accidental cycle of indirect references can't recurse forever.
    /// </summary>
    private const int MaxChainDepth = 32;

    /// <summary>
    /// Most actions read from one root (#2648), truncated like <see cref="MaxChainDepth"/>: /Next
    /// may be an array, so actions that share their followers multiply at every level.
    /// </summary>
    internal const int MaxActions = 1000;

    /// <summary>One root's reading: the actions so far, and each script stream's text, read once.</summary>
    private sealed class State(PdfDocument document)
    {
        public PdfDocument Document { get; } = document;
        public int Actions { get; set; }
        public Dictionary<PdfStream, string?> Scripts { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>
    /// Parse a top-level action reference. Accepts either an action dictionary
    /// (/S ...) or — for legacy /OpenAction only — a bare destination array
    /// ([page /Fit ...]), which is modeled as an implicit GoTo. Returns null if
    /// <paramref name="raw"/> is null or resolves to neither shape.
    /// </summary>
    public static PdfAction? Parse(PdfDocument doc, PdfObject? raw)
    {
        if (raw == null) return null;
        var resolved = doc.Resolve(raw);

        if (resolved is PdfArray destArray)
        {
            var pageNum = ResolveDestinationArrayPage(doc, destArray);
            return new PdfAction { Type = "GoTo", DestinationPage = pageNum };
        }

        if (resolved is not PdfDictionary dict) return null;
        return ParseDictionary(new State(doc), dict, depth: 0);
    }

    /// <summary>
    /// Parse an additional-actions (/AA) dictionary into a map of trigger name
    /// (e.g. "O", "C", "WC", "WS", "DS", "WP", "DP") to the parsed action.
    /// Returns an empty dictionary if <paramref name="aaObj"/> is null or not a dictionary.
    /// </summary>
    public static Dictionary<string, PdfAction> ParseAdditionalActions(PdfDocument doc, PdfObject? aaObj)
    {
        var result = new Dictionary<string, PdfAction>();
        if (aaObj == null) return result;
        if (doc.Resolve(aaObj) is not PdfDictionary aaDict) return result;

        foreach (var kvp in aaDict)
        {
            var action = Parse(doc, kvp.Value);
            if (action != null)
                result[kvp.Key.Value] = action;
        }

        return result;
    }

    private static PdfAction ParseDictionary(State state, PdfDictionary dict, int depth)
    {
        var doc = state.Document;
        state.Actions++;
        var type = dict.ResolveName(doc, "S") ?? "Unknown";

        string? uri = null;
        string? js = null;
        string? namedName = null;
        int? destPage = null;

        switch (type)
        {
            case "URI":
                var uriObj = doc.Resolve(dict.GetOptional("URI") ?? (PdfObject)PdfNull.Instance);
                uri = (uriObj as PdfString)?.Value;
                break;

            case "JavaScript":
                js = DecodeJavaScript(state, dict.GetOptional("JS"));
                break;

            case "Named":
                namedName = dict.ResolveName(doc, "N");
                break;

            case "GoTo":
                var dRaw = dict.GetOptional("D");
                if (dRaw != null)
                    destPage = ResolveDestination(doc, dRaw);
                break;

            default:
                // GoToR, GoToE, Launch, SubmitForm, ResetForm, ImportData, Hide,
                // SetOCGState, Rendition, Trans, GoTo3DView, and anything else —
                // modeled by Type alone; excise never executes any action, so
                // there is no behavioral gap in leaving these fields unset.
                break;
        }

        IReadOnlyList<PdfAction>? next = null;
        if (depth < MaxChainDepth)
        {
            var nextObj = dict.GetOptional("Next");
            if (nextObj != null)
                next = ParseNextChain(state, doc.Resolve(nextObj), depth + 1);
        }

        return new PdfAction { Type = type, Uri = uri, JavaScriptSource = js, NamedActionName = namedName, DestinationPage = destPage, Next = next };
    }

    private static IReadOnlyList<PdfAction> ParseNextChain(State state, PdfObject resolvedNext, int depth)
    {
        var doc = state.Document;
        var list = new List<PdfAction>();

        if (resolvedNext is PdfDictionary singleDict)
        {
            if (state.Actions < MaxActions)
                list.Add(ParseDictionary(state, singleDict, depth));
        }
        else if (resolvedNext is PdfArray arr)
        {
            foreach (var item in arr)
            {
                if (state.Actions >= MaxActions)
                    break;
                if (doc.Resolve(item) is PdfDictionary itemDict)
                    list.Add(ParseDictionary(state, itemDict, depth));
            }
        }

        return list;
    }

    /// <summary>
    /// Resolve a GoTo action's /D entry (direct destination array, or a name/string
    /// referring into the document's named-destination map) to a 1-based page number.
    /// </summary>
    private static int? ResolveDestination(PdfDocument doc, PdfObject dRaw)
    {
        var resolved = doc.Resolve(dRaw);

        if (resolved is PdfArray arr)
            return ResolveDestinationArrayPage(doc, arr);

        string? name = resolved switch
        {
            PdfName n => n.Value,
            PdfString s => s.Value,
            _ => null,
        };

        if (name != null && doc.GetNamedDestinations().TryGetValue(name, out var namedDest))
            return namedDest.PageNumber;

        return null;
    }

    private static int? ResolveDestinationArrayPage(PdfDocument doc, PdfArray destArray)
        => destArray.Count > 0 && doc.TryGetPageNumber(destArray[0], out var pageNum) ? pageNum : null;

    /// <summary>
    /// Decode a /JS entry, which per spec may be either a text string or a stream
    /// containing the script text. Reuses <see cref="PdfString"/>'s text-string
    /// decoding (UTF-16BE-with-BOM, UTF-8-with-BOM, or PDFDocEncoding) for both shapes.
    /// </summary>
    private static string? DecodeJavaScript(State state, PdfObject? jsObj)
    {
        if (jsObj == null) return null;
        switch (state.Document.Resolve(jsObj))
        {
            case PdfString s:
                return s.Value;
            case PdfStream stream:
                if (!state.Scripts.TryGetValue(stream, out var text))
                    state.Scripts[stream] = text = TryDecodeStreamText(stream);
                return text;
            default:
                return null;
        }
    }

    private static string? TryDecodeStreamText(PdfStream stream)
    {
        try
        {
            return new PdfString(stream.DecodedData).Value;
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            return null;
        }
    }
}
