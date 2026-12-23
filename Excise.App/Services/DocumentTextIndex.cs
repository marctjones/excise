using Excise.Core.Primitives;
using Microsoft.Extensions.Logging;
using Excise.Core.Document;
using Excise.Core.Text;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Excise.App.Services;

/// <summary>
/// In-memory full-text index for one open document. Extracts each page's
/// text and word list once, so later searches don't pay the per-page
/// extraction cost on every keystroke.
///
/// Nothing is extracted until someone searches (#2311): a page is indexed the
/// first time a search or the background build reaches it, whichever comes
/// first, and never twice. Opening a document costs no extraction and holds no
/// words.
/// </summary>
/// <remarks>
/// <para>The index keeps <see cref="IndexedWord"/>s — each word's text and
/// bounding box — not <see cref="Word"/>s, and it leaves no letters cached on
/// the pages it visits (#1485). A <see cref="Word"/> holds its
/// <see cref="Letter"/>s, and building the index used to prime every page's
/// letter cache as a side effect, so an indexed document retained all of its
/// letters for its lifetime. Measured with dotnet-gcdump on
/// irs-1040-instructions.pdf, opened and indexed: GC heap 136.1 MB with
/// 595,373 letters and 110,654 words live, and 42.4 MB with neither once the
/// index kept only this. Search reads exactly a word's text and box, so that
/// is all this keeps. Anything that needs letters — selection, the
/// accessibility MCID bridge, and redaction above all — reads
/// <see cref="PdfPage.Letters"/>, which walks the page's current bytes.</para>
/// <para>The index is a snapshot of the document when it was built. Every GUI
/// mutation restarts it through <c>DocumentTextIndexSession.Start</c>.</para>
/// </remarks>
internal sealed class DocumentTextIndex
{
    private readonly PdfDocument _doc;
    private readonly ILogger _logger;
    private readonly string?[] _pageTexts;
    private readonly IReadOnlyList<IndexedWord>?[] _pageWords;
    private readonly IReadOnlyList<PdfAnnotation>?[] _pageAnnotations;
    private readonly object[] _pageLocks;
    private readonly bool[] _pageUnreadable;
    private readonly object _buildLock = new();
    private Task? _buildTask;
    private int _pagesIndexed;
    private volatile bool _ready;

    public DocumentTextIndex(PdfDocument doc, ILogger logger)
    {
        _doc = doc ?? throw new ArgumentNullException(nameof(doc));
        _logger = logger;
        _pageTexts = new string?[doc.PageCount];
        _pageWords = new IReadOnlyList<IndexedWord>?[doc.PageCount];
        _pageAnnotations = new IReadOnlyList<PdfAnnotation>?[doc.PageCount];
        _pageUnreadable = new bool[doc.PageCount];
        _pageLocks = new object[doc.PageCount];
        for (int i = 0; i < _pageLocks.Length; i++)
            _pageLocks[i] = new object();
        _ready = doc.PageCount == 0;
    }

    public int PageCount => _doc.PageCount;

    public int PagesIndexed => _pagesIndexed;
    public bool IsReady => _ready;

    /// <summary>
    /// Walk every page once and cache its extracted text + words. Reports
    /// progress as <c>(pagesDone, totalPages)</c> for status-bar binding.
    /// Idempotent — calling again after Ready returns immediately.
    /// </summary>
    public Task BuildAsync(IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (_ready) return Task.CompletedTask;

        lock (_buildLock)
        {
            if (_ready) return Task.CompletedTask;
            if (_buildTask is { IsCompleted: false })
                return _buildTask.WaitAsync(cancellationToken);

            _buildTask = Task.Run(() => BuildCore(progress, cancellationToken), cancellationToken);
            return _buildTask;
        }
    }

    private void BuildCore(IProgress<(int Done, int Total)>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            for (int i = 0; i < _doc.PageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsPageIndexed(i)) continue;
                EnsurePageIndexed(i, cancellationToken);
                progress?.Report((_pagesIndexed, _doc.PageCount));
            }
            // A search may have indexed the tail, so the loop above need not
            // have reported the last page. The final report clears the status.
            progress?.Report((_doc.PageCount, _doc.PageCount));
            _logger.LogInformation("Text index built ({Pages} pages)", _doc.PageCount);
        }
        catch (OperationCanceledException) { /* expected on doc switch */ }
        catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogError(ex, "Text index build failed at page {Page}", _pagesIndexed);
        }
    }

    /// <summary>
    /// Indexes page <paramref name="pageIndex"/> if nothing has yet. The search
    /// and the background build both come through here, and a per-page lock
    /// means a page they reach together is walked once (#2311).
    /// </summary>
    /// <remarks>
    /// A page whose text cannot be extracted is indexed as empty and logged, and
    /// <see cref="IsPageUnreadable"/> says so, so a search can report it (#2385).
    /// </remarks>
    public void EnsurePageIndexed(int pageIndex, CancellationToken cancellationToken = default)
    {
        if (IsPageIndexed(pageIndex)) return;
        lock (_pageLocks[pageIndex])
        {
            if (IsPageIndexed(pageIndex)) return;
            string text;
            IReadOnlyList<IndexedWord> words;
            IReadOnlyList<PdfAnnotation> annotations = [];
            try
            {
                var page = _doc.GetPage(pageIndex + 1);
                // #1485: NOT page.Text + page.GetWords(). Those cache the
                // page's letters, and holding every page's letters is the
                // retention this index exists without. The store's arrays are
                // shared with live search, so this holds no second copy.
                (text, words) = PageWordStore.Get(page, cancellationToken);
                // Comment and form-value text is not page text; kept so a
                // search does not parse every page's /Annots again (#2311).
                annotations = PdfSearchService.SearchableAnnotations(page);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                _logger.LogWarning(ex, "Text index could not extract page {Page}", pageIndex + 1);
                (text, words) = (string.Empty, Array.Empty<IndexedWord>());
                Volatile.Write(ref _pageUnreadable[pageIndex], true);
            }
            // Words and annotations before text: IsPageIndexed keys off the
            // text, and a concurrent search must never see a page as indexed
            // while the rest is still missing.
            Volatile.Write(ref _pageAnnotations[pageIndex], annotations);
            Volatile.Write(ref _pageWords[pageIndex], words);
            Volatile.Write(ref _pageTexts[pageIndex], text);
            if (Interlocked.Increment(ref _pagesIndexed) == _pageTexts.Length)
                _ready = true;
        }
    }

    /// <summary>
    /// True once page <paramref name="pageIndex"/> is in the cache. Search
    /// for a partially-built index can fall back to live extraction for
    /// the un-indexed tail.
    /// </summary>
    public bool IsPageIndexed(int pageIndex) =>
        pageIndex >= 0 && pageIndex < _pageTexts.Length && Volatile.Read(ref _pageTexts[pageIndex]) != null;

    /// <summary>
    /// True when page <paramref name="pageIndex"/> was indexed as empty because its text could
    /// not be extracted (#2385): a search found nothing there because it could not look.
    /// </summary>
    public bool IsPageUnreadable(int pageIndex) =>
        pageIndex >= 0 && pageIndex < _pageUnreadable.Length && Volatile.Read(ref _pageUnreadable[pageIndex]);

    /// <summary>Cached page text. Throws if the page hasn't been indexed yet.</summary>
    public string GetPageText(int pageIndex) =>
        _pageTexts[pageIndex] ?? throw new InvalidOperationException(
            $"Page {pageIndex} not yet indexed");

    /// <summary>
    /// The page's annotations that carry searchable comment or form-value
    /// text. Throws if the page hasn't been indexed yet.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> GetPageAnnotations(int pageIndex) =>
        _pageAnnotations[pageIndex] ?? throw new InvalidOperationException(
            $"Page {pageIndex} not yet indexed");

    /// <summary>Cached page words. Throws if the page hasn't been indexed yet.</summary>
    public IReadOnlyList<IndexedWord> GetPageWords(int pageIndex) =>
        _pageWords[pageIndex] ?? throw new InvalidOperationException(
            $"Page {pageIndex} not yet indexed");
}

/// <summary>
/// What search needs of a <see cref="Word"/>: its text and bounding box, and
/// not its letters (#1485).
/// </summary>
/// <remarks>
/// Both values are copied from the <see cref="Word"/> as they are — the same
/// string instance and the same four doubles — except that U+FFFF is left out and
/// the words of a right-to-left line are in reading order (#2613,
/// <see cref="RightToLeftWordOrder"/>).
/// <para>#2242: <paramref name="Parts"/> is the word cut at every
/// <see cref="Excise.Core.Text.TextSelectionEngine.IsLooseWordGap"/> (pdfTeX's kerned
/// word space), or null when there is no such gap. Only the second, term-with-a-space
/// pass of Find reads it; the words themselves are unchanged.</para>
/// </remarks>
internal readonly record struct IndexedWord(string Text, PdfRectangle BoundingBox, IndexedWord[]? Parts = null)
{
    internal static IndexedWord[] FromWords(IReadOnlyList<Word> words)
    {
        words = RightToLeftWordOrder.Apply(words);
        var result = new IndexedWord[words.Count];
        for (int i = 0; i < result.Length; i++)
            result[i] = new IndexedWord(TextOf(words[i]), words[i].BoundingBox, PartsOf(words[i]));
        return result;
    }

    /// <summary>
    /// The word without U+FFFF, which is not a character (#2613). XeLaTeX writes it for a glyph
    /// its font lacks. Nobody can type it, and redaction does not let it part a phrase over a line break.
    /// </summary>
    private static string TextOf(Word word) =>
        word.Text.Contains('\uFFFF') ? word.Text.Replace("\uFFFF", "", StringComparison.Ordinal) : word.Text;

    private static IndexedWord[]? PartsOf(Word word)
    {
        var breaks = TextSelectionEngine.LooseWordBreaks(word.Letters);
        if (breaks.Count == 0) return null;
        var parts = new IndexedWord[breaks.Count + 1];
        var from = 0;
        for (var p = 0; p < parts.Length; p++)
        {
            var to = p < breaks.Count ? breaks[p] : word.Letters.Count;
            var part = new Word(word.Letters.Skip(from).Take(to - from).ToArray());
            parts[p] = new IndexedWord(TextOf(part), part.BoundingBox);
            from = to;
        }
        return parts;
    }
}
