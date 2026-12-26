using System.Linq;
using Excise.Core.Content;
using Excise.Core.Primitives;

namespace Excise.Core.Text;

/// <summary>
/// Tiling-pattern cells, soft-mask groups and Type3 glyph procedures the page
/// draws. Their glyphs never join the page letters; this owner collects those
/// streams during the walk and, after it, records the ones that draw text
/// (or could not be read) so redaction can report them.
/// Reach of each carrier is <see cref="NestedCarrierReach"/>.
/// </summary>
internal sealed class NestedTextCarrierProbe(TextExtractor extractor)
{
    private readonly TextExtractor _e = extractor;
    private readonly List<(PdfStream Stream, string Kind, PdfDictionary? Scope, PdfDictionary? ExtraResources)> _candidates = new();
    private readonly HashSet<PdfStream> _seen = new();
    private readonly HashSet<PdfDictionary> _type3FontsSeen = new();
    private PdfDictionary? _lastShowFont;
    private readonly List<NestedTextCarrier> _found = new();

    internal IReadOnlyList<NestedTextCarrier> Found => _found;

    internal void Reset()
    {
        _candidates.Clear();
        _seen.Clear();
        _type3FontsSeen.Clear();
        _lastShowFont = null;
        _found.Clear();
    }

    /// <summary>A Type3 font about to show glyphs: each glyph procedure is a nested carrier.</summary>
    internal void NoteType3Font(ContentStreamWalker walker)
    {
        var font = walker.CurrentFont;
        if (font == null || ReferenceEquals(font, _lastShowFont)) return;
        _lastShowFont = font;
        _e._reach.ShowFontIsType3 = font.GetNameOrNull("Subtype") == "Type3";
        if (!_e._reach.ShowFontIsType3 || !_type3FontsSeen.Add(font)) return;
        if (_e._page.Document.Resolve(font.GetOptional("CharProcs") ?? PdfNull.Instance) is not PdfDictionary procs)
            return;
        // §9.6.5: a glyph procedure's resources are the font's /Resources.
        var fontResources = _e._page.Document.Resolve(font.GetOptional("Resources") ?? PdfNull.Instance) as PdfDictionary;
        foreach (var value in procs.Values)
            if (_e._page.Document.Resolve(value) is PdfStream proc)
            {
                Note(proc, "Type3 glyph procedure", fontResources, walker);
                _e._reach.NoteType3Procedure(proc, font);
            }
    }

    internal void Note(PdfStream stream, string kind, PdfDictionary? extraResources, ContentStreamWalker walker)
    {
        if (_seen.Add(stream))
            _candidates.Add((stream, kind, walker.ActiveResources.FirstOrDefault(), extraResources));
    }

    /// <summary>
    /// Walk each nested carrier the page drew through the same walker and
    /// sink, keep only what it says (its letters never join the page's), and
    /// record those that draw text. A carrier found inside another is probed
    /// in turn; the form depth bound and cycle set apply as for <c>Do</c>.
    /// Geometry is not used: where a tiling cell repeats, or where a glyph
    /// procedure lands in glyph space, is not computed here.
    /// </summary>
    internal void Probe(CancellationToken cancellationToken)
    {
        for (var i = 0; i < _candidates.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (stream, kind, scope, extraResources) = _candidates[i];
            if (stream.IsFiltered && !stream.TryEnsureDecoded())
            {
                _found.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, null,
                    Reach: _e._reach.ReachOf(stream, drawn: null), Unread:
                    $"its /Filter {string.Join(" ", stream.Filters.Select(f => "/" + f))} could not be decoded" +
                    (stream.DecodeFailureReason is { } why ? $" ({why})" : "")));
                continue;
            }

            var walker = _e.CreateWalker(Array.Empty<byte>());
            if (scope != null) walker.PushResources(scope);
            if (extraResources != null) walker.PushResources(extraResources);

            var start = _e._letters.Count;
            // Like an annotation appearance, a probed carrier starts outside
            // every marked-content span the page left open, and leaves none.
            var savedHidden = _e._hiddenOptionalContentDepth;
            var savedUnscoped = _e._unscopedHiddenDepth;
            var savedUnscopedCount = _e._unscopedHiddenStack.Count;
            var savedMcid = _e._currentMcid;
            var savedActualText = _e._currentActualText;
            _e._actualTextStack.Push(_e._currentActualText = null);
            _e._hiddenOptionalContentDepth = 0;
            _e._unscopedHiddenDepth = 0;
            string? unread = null;
            try
            {
                _e.RunFormXObject(walker, stream, fromIdentityCtm: true);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // A malformed carrier the page walk never entered must not
                // fail the page's extraction; it is reported unexamined.
                unread = $"it could not be read ({ex.Message})";
            }
            finally
            {
                while (_e._unscopedHiddenStack.Count > savedUnscopedCount)
                    _e._unscopedHiddenStack.Pop();
                _e._hiddenOptionalContentDepth = savedHidden;
                _e._unscopedHiddenDepth = savedUnscoped;
                _e._currentMcid = savedMcid;
                _e._actualTextStack.Pop();
                _e._currentActualText = savedActualText;
            }

            var drawn = _e._letters.GetRange(start, _e._letters.Count - start);
            _e._letters.RemoveRange(start, _e._letters.Count - start);
            BidiReorderer.ReorderByPlace(drawn);
            var text = string.Concat(drawn.Select(l => l.Value));
            if (unread != null)
                _found.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, null, unread,
                    _e._reach.ReachOf(stream, drawn: null)));
            else if (!string.IsNullOrWhiteSpace(text))
                _found.Add(new NestedTextCarrier(stream, kind, extraResources ?? scope, text,
                    Reach: _e._reach.ReachOf(stream, drawn)));
        }
    }
}
