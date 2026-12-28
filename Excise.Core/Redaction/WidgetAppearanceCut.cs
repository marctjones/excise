using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Cuts a term out of the appearances one scrub of a page reaches: the normal (<c>/N</c>), down
/// (<c>/D</c>) and rollover (<c>/R</c>) appearance of each field and widget.
/// </summary>
internal sealed class WidgetAppearanceCut
{
    private static readonly string[] StateKeys = ["D", "R"];

    private readonly PdfPage _page;
    private readonly PdfDocument _document;
    private readonly TermQuery _query;
    private readonly TermScrubState _state;
    private readonly Lazy<PdfDictionary?> _defaultResources;
    // #1098: a single-widget field often merges the field and widget into
    // ONE dictionary, so its /AP is reached twice (as field, as widget).
    // Rewriting removes the term the first time; the second pass would find
    // no match and drop the appearance we just fixed. Process each /AP once.
    private readonly HashSet<PdfDictionary> _processed = new(ReferenceEqualityComparer.Instance);

    /// <param name="state">What the whole redaction has rewritten already, on this page or another.</param>
    public WidgetAppearanceCut(PdfPage page, TermQuery query, TermScrubState state)
    {
        _page = page;
        _document = page.Document;
        _query = query;
        _state = state;
        _defaultResources = new(() => AcroFormDefaultResources(page.Document));
    }

    /// <summary>
    /// #1098 — rewrite the holder's <c>/AP</c> to remove the term's glyphs, or
    /// drop it (leak-safe) if the rewrite can't be done. Each holder is
    /// touched at most once: a field that is its own widget is reached as field
    /// and as widget.
    ///
    /// <para><b>#2041: copy on write.</b> The rewritten content goes into a NEW
    /// stream, and the holder gets its own <c>/AP</c> dictionary pointing at
    /// it. The original stream and dictionary are left to whoever else holds
    /// them: an appearance shared with a widget this scrub did not select is
    /// never edited for one field (a sharer that draws the term is selected
    /// on its own page and gets the same copy, through
    /// <see cref="TermScrubState"/>). Whatever is left unreachable is pruned. A
    /// stream this redaction already wrote is clean and kept, not rewritten
    /// again (finding nothing, a second rewrite used to drop the appearance the
    /// first had just fixed).</para>
    ///
    /// <para><b>#2059: a normal appearance that does not draw the term is
    /// kept.</b> A field's widgets can each draw their own text (a case number on
    /// page 1, another line on page 3); the scrub runs over all of them, and one
    /// that never drew the term used to lose its appearance with the one that
    /// did (the rewrite found nothing, which read as a failure). Kept only when
    /// <see cref="AppearanceStreamRedactor.ProvablyFree"/> shows it, and never
    /// when <paramref name="valueMayBeRestated"/>. A stream that cannot be shown
    /// free and does not read the term (#2043's lying font) is dropped and
    /// counted for the report. A widget that drew the old <c>/V</c> reads the
    /// term, so it is rewritten, never left stale.</para>
    /// </summary>
    public bool Cut(PdfDictionary holder, bool valueMayBeRestated)
    {
        if (_document.Resolve(holder.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary ap)
            return false;   // nothing to touch
        if (!_processed.Add(holder))
            return false;   // already handled via the merged field/widget dict

        // A /N that is a dictionary of states (§12.5.5) has no single readable
        // stream: dropped, as any appearance that cannot be rewritten is.
        if (_document.Resolve(ap.GetOptional("N") ?? PdfNull.Instance) is not PdfStream normal)
            return holder.Remove("AP");

        var replaced = new Dictionary<string, PdfReference>();
        if (!IsKept(normal, valueMayBeRestated))
        {
            if (RewrittenNormal(normal) is not { } replacement)
            {
                if (_state.Undecided.Contains(normal))
                    _state.DroppedUndecidedAppearances++;
                return holder.Remove("AP");   // couldn't rewrite -> drop
            }
            replaced["N"] = replacement;
        }
        var dropped = CutStates(ap, replaced);

        if (replaced.Count == 0 && dropped.Count == 0)
            return false;
        var own = new PdfDictionary();
        foreach (var entry in ap)
            own[entry.Key] = entry.Value;
        foreach (var (key, value) in replaced)
            own[key] = value;
        foreach (var key in dropped)
            own.Remove(key);
        _state.DroppedStateAppearances += dropped.Count;
        holder["AP"] = own;
        return true;
    }

    /// <summary>
    /// Whether <paramref name="normal"/> stays as it is: written by this redaction, so already free of
    /// the term, or shown not to draw it (#2059) when the value cannot be shown in another form.
    /// </summary>
    private bool IsKept(PdfStream normal, bool valueMayBeRestated) =>
        _state.Clean.Contains(normal) || (!valueMayBeRestated && IsFree(normal));

    /// <summary>#2059: <paramref name="normal"/> shown not to draw the term, decided once per stream.</summary>
    private bool IsFree(PdfStream normal)
    {
        if (_state.Free.Contains(normal)) return true;
        if (_state.Rewritten.ContainsKey(normal)) return false;
        if (!AppearanceStreamRedactor.ProvablyFree(
                _page, normal, _defaultResources.Value, _query.Text, _query.CaseSensitive, _query.Separators))
            return false;
        _state.Free.Add(normal);
        return true;
    }

    /// <summary>The copy of <paramref name="normal"/> without the term, or null when none could be written.</summary>
    private PdfReference? RewrittenNormal(PdfStream normal)
    {
        if (_state.Rewritten.TryGetValue(normal, out var replacement))
            return replacement;
        replacement = RewriteIntoCopy(normal);
        _state.Rewritten[normal] = replacement;
        if (replacement == null && !DrawsTerm(normal))
            _state.Undecided.Add(normal);
        return replacement;
    }

    /// <summary>
    /// Rewrite the down and rollover appearances that draw the term, into <paramref name="replaced"/>,
    /// and return the keys of those to drop.
    /// </summary>
    /// <remarks>
    /// <para>#2041: the down (<c>/D</c>) and rollover (<c>/R</c>) appearances are drawn while the
    /// widget is pressed or hovered, and are in the file regardless. They
    /// used to be left as they were: a redaction reported the term removed
    /// while /D still drew it. One that reads the term is rewritten the same
    /// way.</para>
    /// <para>#2043: one that does NOT read the term is dropped and reported, never
    /// left. "Does not read the term" cannot be told apart from "cannot be
    /// read": a font whose <c>/ToUnicode</c> maps every code to U+FFFD, or to another
    /// letter, reads as something else while the stream still holds the
    /// term's codes, and a viewer painting them shows it. Such a state was
    /// left in place and the term counted as removed. The states are optional
    /// (§12.5.5: the viewer falls back to /N), and once the field's value is
    /// cut they show the old one anyway. A state that is not a stream (a
    /// dictionary of states) goes the same way. The rewritten /N is kept:
    /// only the state that could not be rewritten goes.</para>
    /// </remarks>
    private List<string> CutStates(PdfDictionary ap, Dictionary<string, PdfReference> replaced)
    {
        var dropped = new List<string>();
        foreach (var key in StateKeys)
        {
            var resolved = _document.Resolve(ap.GetOptional(key) ?? PdfNull.Instance);
            if (resolved is not PdfStream stream)
            {
                if (resolved is PdfDictionary)
                    dropped.Add(key);
                continue;
            }
            if (_state.Clean.Contains(stream))
                continue;
            if (!_state.Rewritten.TryGetValue(stream, out var replacement))
            {
                replacement = DrawsTerm(stream) ? RewriteIntoCopy(stream) : null;
                _state.Rewritten[stream] = replacement;
            }
            if (replacement == null)
                dropped.Add(key);
            else
                replaced[key] = replacement;
        }
        return dropped;
    }

    private bool DrawsTerm(PdfStream appearance) => AppearanceStreamRedactor.Holds(
        _page, appearance, _defaultResources.Value, _query.Text, _query.CaseSensitive, _query.WholeWord, _query.Separators);

    private PdfReference? RewriteIntoCopy(PdfStream original) =>
        AppearanceStreamRedactor.RewrittenContent(
            _page, original, _defaultResources.Value, _query.Text, _query.CaseSensitive, _query.WholeWord, _query.Separators)
            is { } content
            ? AddRewrittenCopy(original, content)
            : null;

    /// <summary>
    /// A new indirect stream with <paramref name="original"/>'s dictionary
    /// (<c>/BBox</c>, <c>/Matrix</c>, <c>/Resources</c>, ...) and
    /// <paramref name="content"/> as its data, encoded afresh.
    /// </summary>
    private PdfReference AddRewrittenCopy(PdfStream original, byte[] content)
    {
        var copy = new PdfStream();
        foreach (var entry in original)
        {
            if (entry.Key.Value is "Length" or "Filter" or "DecodeParms" or "DL" or "F" or "FFilter" or "FDecodeParms")
                continue;
            copy[entry.Key] = entry.Value;
        }
        copy.DecodedData = content;
        _state.Clean.Add(copy);
        return _document.AddIndirectObject(copy);
    }

    /// <summary>The AcroForm default resources (/DR) — the fonts a producer may
    /// share across fields rather than duplicate in each appearance stream.</summary>
    private static PdfDictionary? AcroFormDefaultResources(PdfDocument document)
    {
        if (document.Resolve(document.Catalog?.GetOptional("AcroForm") ?? PdfNull.Instance) is PdfDictionary acro)
            return document.Resolve(acro.GetOptional("DR") ?? PdfNull.Instance) as PdfDictionary;
        return null;
    }
}
