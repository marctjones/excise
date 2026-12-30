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
/// text once, so later searches don't pay the per-page
/// extraction cost on every keystroke.
///
/// Nothing is extracted until someone searches (#2311): a page is indexed the
/// first time a search or the background build reaches it, whichever comes
/// first, and never twice. Opening a document costs no extraction and holds no
/// text.
/// </summary>
/// <remarks>
/// <para>The index keeps the text of each page and where its letters stand,
/// and leaves no letters cached on the pages it visits (#1485): letters take
/// many times the memory. Anything that needs letters — selection, the
/// accessibility MCID bridge, and redaction above all — reads
/// <see cref="PdfPage.Letters"/>, which walks the page's current bytes.</para>
/// <para>The index is a snapshot of the document when it was built. Every edit replaces it
/// (<c>DocumentTextIndexSession.Follow</c>): a page that is being read while an edit changes it goes
/// into the old index, which nothing asks any more.</para>
/// </remarks>
internal sealed class DocumentTextIndex
{
    private readonly PdfDocument _doc;
    private readonly ILogger _logger;
    private readonly PageTextStore.PageText?[] _pages;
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
        _pages = new PageTextStore.PageText?[doc.PageCount];
        _pageAnnotations = new IReadOnlyList<PdfAnnotation>?[doc.PageCount];
        _pageUnreadable = new bool[doc.PageCount];
        _pageLocks = new object[doc.PageCount];
        for (int i = 0; i < _pageLocks.Length; i++)
            _pageLocks[i] = new object();
        _ready = doc.PageCount == 0;
    }

    /// <summary>
    /// The index after an edit of <paramref name="changedPages"/> (numbers from 1) of the same document, with the pages in
    /// the same places. What <paramref name="before"/> has of the other pages is kept, so only the changed ones are read.
    /// </summary>
    public DocumentTextIndex(DocumentTextIndex before, IReadOnlyCollection<int> changedPages, ILogger logger)
        : this(before._doc, logger)
    {
        for (var i = 0; i < Math.Min(_pages.Length, before._pages.Length); i++)
        {
            // The page last: the other two are complete once it is there.
            if (changedPages.Contains(i + 1) || Volatile.Read(ref before._pages[i]) is not { } text)
                continue;
            _pageAnnotations[i] = before._pageAnnotations[i];
            _pageUnreadable[i] = before._pageUnreadable[i];
            _pages[i] = text;
            _pagesIndexed++;
        }
        _ready = _pagesIndexed == _pages.Length;
    }

    /// <summary>The index is of <paramref name="document"/> with the pages it has now.</summary>
    public bool IsOf(PdfDocument document) => ReferenceEquals(_doc, document) && _pages.Length == document.PageCount;

    public int PageCount => _doc.PageCount;

    public int PagesIndexed => _pagesIndexed;
    public bool IsReady => _ready;

    /// <summary>
    /// Walk every page once and cache its extracted text. Reports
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
            PageTextStore.PageText pageText;
            IReadOnlyList<PdfAnnotation> annotations = [];
            try
            {
                var page = _doc.GetPage(pageIndex + 1);
                // #1485: NOT page.Text. It caches the
                // page's letters, and holding every page's letters is the
                // retention this index exists without. The store's entries are
                // shared with live search, so this holds no second copy.
                pageText = PageTextStore.Get(page, cancellationToken);
                // Comment and form-value text is not page text; kept so a
                // search does not parse every page's /Annots again (#2311).
                annotations = PdfSearchService.SearchableAnnotations(page);
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                _logger.LogWarning(ex, "Text index could not extract page {Page}", pageIndex + 1);
                pageText = new PageTextStore.PageText(string.Empty, Find: null, ShowsOnlyPictures: false);
                Volatile.Write(ref _pageUnreadable[pageIndex], true);
            }
            // Annotations before the page: IsPageIndexed keys off the
            // page, and a concurrent search must never see a page as indexed
            // while the rest is still missing.
            Volatile.Write(ref _pageAnnotations[pageIndex], annotations);
            Volatile.Write(ref _pages[pageIndex], pageText);
            if (Interlocked.Increment(ref _pagesIndexed) == _pages.Length)
                _ready = true;
        }
    }

    /// <summary>
    /// True once page <paramref name="pageIndex"/> is in the cache. Search
    /// for a partially-built index can fall back to live extraction for
    /// the un-indexed tail.
    /// </summary>
    public bool IsPageIndexed(int pageIndex) =>
        pageIndex >= 0 && pageIndex < _pages.Length && Volatile.Read(ref _pages[pageIndex]) != null;

    /// <summary>
    /// True when page <paramref name="pageIndex"/> was indexed as empty because its text could
    /// not be extracted (#2385): a search found nothing there because it could not look.
    /// </summary>
    public bool IsPageUnreadable(int pageIndex) =>
        pageIndex >= 0 && pageIndex < _pageUnreadable.Length && Volatile.Read(ref _pageUnreadable[pageIndex]);

    /// <summary>The cached page. Throws if the page hasn't been indexed yet.</summary>
    internal PageTextStore.PageText GetPage(int pageIndex) =>
        _pages[pageIndex] ?? throw new InvalidOperationException(
            $"Page {pageIndex} not yet indexed");

    /// <summary>Cached page text. Throws if the page hasn't been indexed yet.</summary>
    public string GetPageText(int pageIndex) => GetPage(pageIndex).Text;

    /// <summary>
    /// The page's annotations that carry searchable comment or form-value
    /// text. Throws if the page hasn't been indexed yet.
    /// </summary>
    public IReadOnlyList<PdfAnnotation> GetPageAnnotations(int pageIndex) =>
        _pageAnnotations[pageIndex] ?? throw new InvalidOperationException(
            $"Page {pageIndex} not yet indexed");
}
