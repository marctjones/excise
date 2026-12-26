using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Catalog open action, additional actions and document JavaScript name tree.
/// Excise never executes these; they are parsed for inspection. Lifetime of
/// the open stays on <see cref="PdfDocument"/>.
/// </summary>
internal sealed class PdfDocumentCatalogActions(PdfDocument document)
{
    private readonly PdfDocument _document = document;
    private PdfAction? _openActionCache;
    private bool _openActionParsed;
    private Dictionary<string, PdfAction>? _additionalActionsCache;
    private Dictionary<string, PdfAction>? _documentJavaScriptCache;

    internal void Invalidate()
    {
        _openActionCache = null;
        _openActionParsed = false;
        _additionalActionsCache = null;
        _documentJavaScriptCache = null;
    }

    /// <summary>
    /// The document-open action (/Catalog/OpenAction, ISO 32000-2:2020 §12.3.2 / §12.6).
    /// May be an action dictionary (e.g. a GoTo, or a JavaScript action run on open —
    /// never executed by excise) or, in legacy documents, a bare destination array.
    /// Null if the catalog has no /OpenAction.
    /// </summary>
    internal PdfAction? OpenAction
    {
        get
        {
            if (!_openActionParsed)
            {
                _openActionCache = PdfActionParser.Parse(_document, _document.Catalog.GetOptional("OpenAction"));
                _openActionParsed = true;
            }
            return _openActionCache;
        }
    }

    /// <summary>
    /// Document-level additional actions (/Catalog/AA, ISO 32000-2:2020 §12.6.3, Table 204).
    /// Keys are trigger names: "WC" (before close), "WS" (before save), "DS" (after save),
    /// "WP" (before print), "DP" (after print). Empty if the catalog has no /AA.
    /// Never executed by excise — parsed for round-trip and inspection only.
    /// </summary>
    internal IReadOnlyDictionary<string, PdfAction> AdditionalActions
    {
        get
        {
            _additionalActionsCache ??= PdfActionParser.ParseAdditionalActions(_document, _document.Catalog.GetOptional("AA"));
            return _additionalActionsCache;
        }
    }

    /// <summary>
    /// Document-level JavaScript actions from the /Catalog/Names/JavaScript name tree
    /// (ISO 32000-2:2020 §7.7.4.3) — scripts a conforming viewer would run once, when
    /// the document is opened. Keyed by script name. Never executed by excise;
    /// <see cref="PdfAction.JavaScriptSource"/> exposes the decoded source for
    /// inspection/auditing only. Empty if the catalog has no such name tree.
    /// </summary>
    internal IReadOnlyDictionary<string, PdfAction> DocumentJavaScriptActions
    {
        get
        {
            _documentJavaScriptCache ??= BuildDocumentJavaScriptActions();
            return _documentJavaScriptCache;
        }
    }

    private Dictionary<string, PdfAction> BuildDocumentJavaScriptActions()
    {
        var result = new Dictionary<string, PdfAction>();
        var names = _document.Resolve(_document.Catalog.GetOptional("Names") ?? PdfNull.Instance) as PdfDictionary;
        foreach (var (key, value) in PdfNameTree.Enumerate(_document, names?.GetOptional("JavaScript")))
        {
            if (key is PdfString name && PdfActionParser.Parse(_document, value) is { } action)
                result[name.Value] = action;
        }
        return result;
    }
}
