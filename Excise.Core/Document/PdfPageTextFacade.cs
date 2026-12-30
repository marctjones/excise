using Excise.Content.Text;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Text-engine compatibility members exposed on the document page model.
/// Kept as partial members to preserve the established public API while the
/// implementation and cache ownership remain in <c>core-text</c>.
/// </summary>
/// <remarks>
/// <para><b>The letter cache is bounded per document (#1485).</b> A page's
/// <see cref="Letters"/> and <see cref="GetWords"/> are cached, but only for
/// the <see cref="PdfDocument.PageLetterCacheCapacity"/> most recently used
/// pages of the document; older pages drop them and re-walk their content
/// bytes on next access. Before this every page kept its letters for the
/// document's lifetime once anything had touched it — the text index touches
/// every page, and an accessibility walk or a long selection does too — which
/// was 595,373 <see cref="Excise.Content.Text.Letter"/> objects (76 MB) on
/// irs-1040-instructions.pdf. Eviction only ever DROPS a cache: a re-read walks
/// the page's current bytes through the same <see cref="Excise.Content.Text.TextExtractor"/>,
/// so every consumer, redaction included, sees exactly the letters it would
/// have seen from the cache. What changes is object identity across an
/// eviction, so a caller that compares letters by reference must take them
/// from one read.</para>
/// <para><see cref="Text"/> is not bounded: it is a single string per page and
/// is what a caller that only needs text should keep.</para>
/// </remarks>
public partial class PdfPage
{
    // Written only under _document.TextCacheGate; read lock-free on the hit
    // path (a reference read is atomic, and a stale null only costs a walk).
    private IReadOnlyList<Excise.Content.Text.Letter>? _cachedLetters;
    private string? _cachedText;
    private IReadOnlyList<Excise.Content.Text.Word>? _cachedWords;

    // Bumped by InvalidateTextExtractionCache. An extraction that started
    // before a content change must not store its result after it: that is the
    // "stale letters survive a redaction" failure, reachable whenever a walk
    // and a mutation overlap (the background text index and a GUI redaction).
    private int _textCacheGeneration;

    // Content-stream walks this facade has run for this page. Test seam for
    // "a repeated search walks no page twice" (#1485); production never reads it.
    private int _textWalkCount;

    /// <summary>
    /// The page's text-content generation: bumped by every content rewrite and
    /// every <see cref="InvalidateTextExtractionCache"/>. A caller that keeps
    /// data derived from this page's text stamps it with the generation it was
    /// walked under and must not serve it once this has moved on (#1485).
    /// </summary>
    internal int TextContentGeneration => Volatile.Read(ref _textCacheGeneration);

    /// <summary>Walks run through this facade for this page. For tests (#1485).</summary>
    internal int TextWalkCount => Volatile.Read(ref _textWalkCount);

    /// <summary>
    /// The forms the most recent <see cref="GetLetters"/> walk of this page
    /// could not decode, so their text is in no letter (#1863). Redaction
    /// reports each one rather than calling the page clean.
    /// </summary>
    internal IReadOnlyList<Excise.Objects.Primitives.PdfStream> UndecodableForms { get; private set; }
        = Array.Empty<Excise.Objects.Primitives.PdfStream>();

    /// <summary>
    /// The tiling-pattern cells, soft-mask groups and Type3 glyph procedures
    /// the most recent <see cref="GetLetters"/> walk found this page drawing
    /// that themselves draw text, which is in no letter. Redaction reports
    /// each one rather than calling the page clean.
    /// </summary>
    internal IReadOnlyList<Excise.Content.Text.NestedTextCarrier> NestedTextCarriers { get; private set; }
        = Array.Empty<Excise.Content.Text.NestedTextCarrier>();

    /// <summary>
    /// Get the extracted text content from the page.
    /// Cached on first access; subsequent calls return the cached result.
    /// </summary>
    /// <remarks>
    /// Excludes letters positioned entirely above or below the page's
    /// <see cref="CropBox"/> (#649): producers routinely place production
    /// metadata — filename slugs, proofing notes, workflow IDs — far off-canvas
    /// (e.g. Y &gt; 900 on a 792pt-tall page) using ordinary content-stream text
    /// operators with no reliable tag to distinguish it. Two rejected approaches,
    /// both found by direct measurement against mutool (the parity oracle):
    /// (1) a <c>/Artifact</c>-tag-based filter — on real documents
    /// (irs-1040-instructions.pdf p1) the same tag covers both the off-page junk
    /// AND the genuinely visible, on-page running footer ("Department of the
    /// Treasury..."), so filtering by tag alone hid real, searchable content;
    /// (2) a full bounding-box (X and Y) filter — excise's own X-position
    /// calculation has known drift on some real documents (#90; horizontal
    /// advance-width accumulation, unlike Y which comes from explicit line
    /// operators), and on scotus-trump-v-us.pdf p56 that drift alone pushed
    /// genuinely visible footnote text (confirmed present in mutool's output)
    /// up to ~100pt past the right edge — an X-bounds filter would have deleted
    /// real content to paper over an unrelated, pre-existing position bug.
    /// Every off-page slug measured across the smoke corpus is a pure vertical
    /// violation (Y entirely outside the CropBox, X untouched), so the filter
    /// checks Y only — narrow enough to remove the slug, too narrow to be
    /// tripped by X-axis drift. <see cref="Letters"/> itself is NOT filtered —
    /// redaction reads letters directly and must keep full reach into off-page
    /// content, so only this derived, display/search-facing view is narrowed.
    /// <para>#2607: a marked-content <c>/ActualText</c> replaces what its glyphs say
    /// (ISO 32000-2 §14.9.4), here and in <see cref="GetWords"/>.</para>
    /// </remarks>
    public string Text
    {
        get
        {
            var cached = _cachedText;
            if (cached != null)
                return cached;

            var generation = Volatile.Read(ref _textCacheGeneration);
            var text = BuildPageText(Letters);
            StoreText(text, generation);
            return text;
        }
    }

    /// <summary>
    /// <see cref="Text"/>, or for a damaged page the text that can still be read of it, and why the rest can't.
    /// For showing the text to someone. <see cref="Text"/> itself fails on such a page, because a check that
    /// a word is gone must not take what it can't read for clean.
    /// </summary>
    internal (string Text, string? Missing) GetReadableText()
    {
        try
        {
            return (Text, null);
        }
        catch (Exception ex) when (IsDamagedContent(ex))
        {
            var text = BuildPageText(Excise.Content.Text.TextExtractor.OfWhatIsReadable(this).ExtractLetters());
            if (string.IsNullOrWhiteSpace(text))
                throw;
            return (text, ex.Message);
        }
    }

    /// <summary>The same for <see cref="Letters"/>: for selecting and copying what a damaged page shows.</summary>
    internal IReadOnlyList<Excise.Content.Text.Letter> GetReadableLetters()
    {
        try
        {
            return Letters;
        }
        catch (Exception ex) when (IsDamagedContent(ex))
        {
            return Excise.Content.Text.TextExtractor.OfWhatIsReadable(this).ExtractLetters();
        }
    }

    /// <summary>What reading a page's content throws when its bytes are damaged or refused.</summary>
    private static bool IsDamagedContent(Exception ex) =>
        ex is Excise.Objects.Parsing.PdfParseException or InvalidOperationException and not ObjectDisposedException or NotSupportedException or InvalidDataException;

    /// <summary>
    /// Get all letters extracted from the page with position information.
    /// Cached on first access; subsequent calls return the cached result
    /// while the page stays among the document's most recently used pages
    /// (see the type remarks, #1485).
    /// </summary>
    public IReadOnlyList<Excise.Content.Text.Letter> Letters => GetLetters();

    /// <summary>
    /// The cached <see cref="Letters"/>, or null when the page has not been walked or its letters
    /// were evicted. Never walks the page: for a UI-thread caller that only needs a hint, such as
    /// the viewer's hover cursor (#2320), where a first walk of a heavy page would stall input.
    /// </summary>
    internal IReadOnlyList<Excise.Content.Text.Letter>? CachedLettersOrNull => Volatile.Read(ref _cachedLetters);

    /// <summary>
    /// <see cref="Letters"/> with a cancellation token, so a caller with a
    /// timeout can abandon extraction of a hostile or very large page instead
    /// of blocking until it finishes (#982; CLAUDE.md Pitfall 3). A cancelled
    /// call throws <see cref="OperationCanceledException"/> and caches nothing,
    /// so a later call re-runs the extraction rather than returning a partial
    /// letter list.
    /// </summary>
    public IReadOnlyList<Excise.Content.Text.Letter> GetLetters(
        CancellationToken cancellationToken = default)
    {
        if (_cachedLetters != null)
        {
            lock (_document.TextCacheGate)
            {
                // Re-read under the gate: an eviction between the check and
                // here must fall through to a walk, not return null.
                if (_cachedLetters is { } cached)
                {
                    _document.MarkPageLettersUsedLocked(this);
                    return cached;
                }
            }
        }

        var generation = Volatile.Read(ref _textCacheGeneration);
        Interlocked.Increment(ref _textWalkCount);
        var extractor = new Excise.Content.Text.TextExtractor(this);
        var letters = extractor.ExtractLetters(cancellationToken);
        UndecodableForms = extractor.UndecodableForms;
        NestedTextCarriers = extractor.NestedTextCarriers;

        lock (_document.TextCacheGate)
        {
            if (generation != _textCacheGeneration)
                return letters; // the content changed during the walk; cache nothing

            // A concurrent reader may have stored first. Return ITS list so
            // every caller that got a cached result holds the same objects.
            _cachedLetters ??= letters;
            _document.MarkPageLettersUsedLocked(this);
            return _cachedLetters;
        }
    }

    /// <summary>
    /// Get all words extracted from the page.
    /// A word is a sequence of letters separated by whitespace.
    /// Cached on first access; subsequent calls return the cached result
    /// while the page's letters stay cached (see the type remarks, #1485).
    /// </summary>
    /// <returns>List of words with their letters and bounding boxes.</returns>
    public IReadOnlyList<Excise.Content.Text.Word> GetWords()
    {
        if (_cachedWords != null)
        {
            lock (_document.TextCacheGate)
            {
                if (_cachedWords is { } cached)
                {
                    _document.MarkPageLettersUsedLocked(this);
                    return cached;
                }
            }
        }

        var letters = Letters;
        var words = Excise.Content.Text.TextExtractor.BuildWords(Excise.Content.Text.ActualTextReading.Read(letters));
        lock (_document.TextCacheGate)
        {
            // Words hold letters, so they are cached only alongside the exact
            // letter list they were built from. Storing them after that list
            // was evicted or invalidated would retain letters outside the
            // bound, or serve words from bytes that no longer exist.
            if (!ReferenceEquals(_cachedLetters, letters))
                return words;
            _cachedWords ??= words;
            return _cachedWords;
        }
    }

    /// <summary>
    /// The page's text, and the page as Find searches it, for a caller that keeps them for every page and must not
    /// leave the page's letters cached behind it (#1485).
    /// </summary>
    /// <remarks>
    /// Same bytes, same walker and the same text as <see cref="Text"/>: when the page's letters are already cached they
    /// are reused, otherwise the page is walked and the letters are dropped. Neither path touches the document's
    /// most-recently-used order, so a background build does not evict the pages a reader is working on. The text is
    /// cached (it is one string); the letters are not.
    /// </remarks>
    internal (string Text, Excise.Content.Text.Search.PageFind Find, int Generation, bool IsDamaged) ReadForFind(
        CancellationToken cancellationToken = default)
    {
        // Read BEFORE the letters, and returned: a rewrite that lands during
        // or after the walk moves the generation past this value, so a caller
        // that stamps its copy with it can never serve that copy afterwards.
        var generation = Volatile.Read(ref _textCacheGeneration);
        var letters = _cachedLetters;
        if (letters == null)
        {
            Interlocked.Increment(ref _textWalkCount);
            try
            {
                letters = new Excise.Content.Text.TextExtractor(this).ExtractLetters(cancellationToken);
            }
            catch (Exception ex) when (IsDamagedContent(ex))
            {
                // Find shows what is there and is told that more may be. A redaction reads the page itself, and refuses it.
                letters = Excise.Content.Text.TextExtractor.OfWhatIsReadable(this).ExtractLetters(cancellationToken);
                return (BuildPageText(letters), new Excise.Content.Text.Search.PageFind(letters), generation, IsDamaged: true);
            }
        }

        var text = _cachedText;
        if (text == null)
        {
            text = BuildPageText(letters);
            StoreText(text, generation);
        }
        return (text, new Excise.Content.Text.Search.PageFind(letters), generation, IsDamaged: false);
    }

    /// <summary>
    /// This page's text per marked-content id: for each <c>/MCID</c>, the
    /// <see cref="Excise.Content.Text.Letter.Value"/>s of the letters carrying it,
    /// concatenated in letter order (#1485). What
    /// <see cref="PdfDocument.ResolveStructElementText"/> appends for one
    /// reference, from one walk of the page, without keeping the letters.
    /// </summary>
    /// <remarks>
    /// <para>The accessibility structure walk resolves every tagged element's
    /// text this way. It used to scan the page's letters once per element,
    /// which was cheap only because every page's letters were kept for the
    /// document's lifetime. With letters bounded to a few pages, a walk over
    /// irs-1040-instructions.pdf repeated at ~165 ms against ~33 ms before;
    /// this map is text-sized and makes the repeat a dictionary lookup.</para>
    /// <para>Stamped with the generation it was walked under and served only
    /// while the page is still at it, so a content rewrite — which bumps the
    /// generation before and after the bytes change — makes the next read walk
    /// the new bytes. A stale map is replaced on that read, never returned.</para>
    /// </remarks>
    internal IReadOnlyDictionary<int, string> GetMarkedContentText(CancellationToken cancellationToken = default)
    {
        var generation = Volatile.Read(ref _textCacheGeneration);
        if (_markedContentText is { } entry && entry.Generation == generation)
            return entry.Text;

        var letters = _cachedLetters;
        if (letters == null)
        {
            Interlocked.Increment(ref _textWalkCount);
            letters = new Excise.Content.Text.TextExtractor(this).ExtractLetters(cancellationToken);
        }

        var builders = new Dictionary<int, System.Text.StringBuilder>();
        foreach (var letter in Excise.Content.Text.ActualTextReading.Read(letters))
        {
            if (letter.MarkedContentId is not int mcid)
                continue;
            if (!builders.TryGetValue(mcid, out var sb))
                builders[mcid] = sb = new System.Text.StringBuilder();
            sb.Append(letter.Value);
        }

        var text = new Dictionary<int, string>(builders.Count);
        foreach (var (mcid, sb) in builders)
            text[mcid] = sb.ToString();

        // A reference assignment is atomic; a lost race stores an older stamp,
        // which only costs a walk because a stale stamp is never served.
        _markedContentText = new MarkedContentTextEntry(generation, text);
        return text;
    }

    private sealed record MarkedContentTextEntry(int Generation, IReadOnlyDictionary<int, string> Text);

    private MarkedContentTextEntry? _markedContentText;

    /// <summary>
    /// True while this page holds its letter list. For tests of the #1485
    /// bound; production code reads <see cref="Letters"/>.
    /// </summary>
    internal bool HasCachedLetters => Volatile.Read(ref _cachedLetters) != null;

    /// <summary>
    /// <see cref="Text"/> as the glyphs alone say it, with no <c>/ActualText</c> read (#2607):
    /// what a check that a redacted term is gone must also search, because an
    /// <c>/ActualText</c> can say something else over glyphs that spell the term.
    /// </summary>
    internal string PaintedText
    {
        get
        {
            // Without an /ActualText the two readings are one, and Text keeps it.
            var generation = Volatile.Read(ref _textCacheGeneration);
            var letters = Letters;
            return _cachedText is { } text && ReferenceEquals(Excise.Content.Text.ActualTextReading.Read(letters), letters) &&
                generation == Volatile.Read(ref _textCacheGeneration)
                ? text
                : JoinPageText(letters);
        }
    }

    private string BuildPageText(IReadOnlyList<Excise.Content.Text.Letter> letters) =>
        JoinPageText(Excise.Content.Text.ActualTextReading.Read(letters));

    private string JoinPageText(IReadOnlyList<Excise.Content.Text.Letter> letters) =>
        Excise.Content.Text.TextSelectionEngine.JoinText(
            InPageTextOrder(letters),
            Excise.Content.Text.WhitespaceMode.LineFaithful);

    private List<Excise.Content.Text.Letter> InPageTextOrder(IReadOnlyList<Excise.Content.Text.Letter> letters)
    {
        var cropBox = CropBox.Normalize();
        var visible = new List<Excise.Content.Text.Letter>(letters.Count);
        // #1047: collapse overprinted stacks in stream order, before any
        // reading-order sort, so only true neighbours in the stream merge.
        foreach (var letter in Excise.Content.Text.OverprintedGlyphs.Representatives(letters))
        {
            var glyphBox = letter.GlyphRectangle.Normalize();
            if (glyphBox.Top <= cropBox.Bottom || glyphBox.Bottom >= cropBox.Top)
                continue;
            visible.Add(letter);
        }

        return Excise.Content.Text.TextSelectionEngine.ReadLateGlyphsOnTheirLine(
            Excise.Content.Text.TextSelectionEngine.SortPageTextOrder(visible));
    }

    /// <summary>
    /// <see cref="Text"/>, and where on the page each character of it stands (#2782). This is what the
    /// file holds; <see cref="GetShownTextWithPositions"/> reads what the page shows.
    /// </summary>
    /// <param name="cancellationToken">Gives up reading a very large page.</param>
    /// <returns>
    /// The text, and one entry for each Unicode code point of it (<c>string.EnumerateRunes</c>, which
    /// counts half of a surrogate pair as one), in the page's own units (y up). The boxes of a line are
    /// all as high as the line. A glyph that reads as several characters, such as a ligature, is shared
    /// out among them in equal parts. A space that is only a gap on the page has the gap's box. A line
    /// end has null, and so has a space where the letters around it leave no gap.
    /// </returns>
    public (string Text, IReadOnlyList<PdfRectangle?> Positions) GetTextWithPositions(
        CancellationToken cancellationToken = default) =>
        JoinWithPositions(GetLetters(cancellationToken));

    /// <summary>
    /// The text a reader of the page sees, and where each character of it stands (#2782). Text in layers
    /// that are off is left out, text painted several times in one place to look bold is read once, and a
    /// form field or note reads as what it draws, without its stored value. Never use it to decide what
    /// the file holds; that is <see cref="GetTextWithPositions"/>.
    /// </summary>
    /// <param name="cancellationToken">Gives up reading a very large page.</param>
    /// <returns>The text and its positions, as <see cref="GetTextWithPositions"/> returns them.</returns>
    public (string Text, IReadOnlyList<PdfRectangle?> Positions) GetShownTextWithPositions(
        CancellationToken cancellationToken = default) =>
        JoinWithPositions(Excise.Content.Text.RepeatedLetters.LeaveOut(
            Excise.Content.Text.TextExtractor.AsDrawn(this)
                .ExtractLetters(cancellationToken)
                .Where(letter => !letter.IsInHiddenOptionalContent)));

    private (string Text, IReadOnlyList<PdfRectangle?> Positions) JoinWithPositions(
        IReadOnlyList<Excise.Content.Text.Letter> letters) =>
        Excise.Content.Text.TextPositions.Join(InPageTextOrder(Excise.Content.Text.ActualTextReading.Read(letters)));

    private void StoreText(string text, int generation)
    {
        lock (_document.TextCacheGate)
        {
            if (generation == _textCacheGeneration)
                _cachedText ??= text;
        }
    }

    /// <summary>
    /// Drop this page's letters and words because the document's bound
    /// evicted it (#1485). Not a content change: the text stays, and the
    /// generation is untouched so an in-flight walk of the same bytes may
    /// still store its result.
    /// </summary>
    internal void ReleaseLetterCacheLocked()
    {
        _cachedLetters = null;
        _cachedWords = null;
    }

    /// <summary>
    /// Clear cached text extraction after this page's content bytes, or
    /// page-adjacent structures such as annotations or form fields, change.
    /// </summary>
    /// <remarks>
    /// Redaction depends on this: every <c>SetContentStream</c> /
    /// <c>SetContentStreamBytes</c> calls it, so the next <see cref="Letters"/>
    /// read after a rewrite walks the rewritten bytes. The generation bump
    /// also stops a walk that started before the rewrite from storing its
    /// now-stale letters afterwards (#1485).
    /// </remarks>
    internal void InvalidateTextExtractionCache()
    {
        lock (_document.TextCacheGate)
        {
            _textCacheGeneration++;
            _cachedLetters = null;
            _cachedText = null;
            _cachedWords = null;
            _document.ForgetPageLettersLocked(this);
        }
    }
}
