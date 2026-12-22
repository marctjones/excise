using System;
using System.Collections.Generic;
using System.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Core.Primitives;
using Excise.Core.Redaction.Recovery;
using Excise.Core.Text;

namespace Excise.Core.Redaction;

/// <summary>
/// Redacts reviewed terms, leaving the matches the reviewer kept (#2567).
/// </summary>
/// <remarks>
/// <para>A kept match is followed by its letters, not its place. Each removal re-reads the page, and closing a
/// gap moves the rest of the line, so after every change the page's letters are lined up with the letters before
/// it, less the ones just removed. When they do not line up, a letter that has not moved is still recognised;
/// otherwise the match loses its protection and is reported as lost, never silently left or removed.</para>
/// <para>What one term keeps, another term may remove. Every kept match is resolved before the first
/// change, because the reviewer saw the document as it was then.</para>
/// <para>Keeping a match on a page protects nothing else: the term still leaves bookmarks, other comments and
/// document properties. A marked-content <c>/ActualText</c> is cut too, so a kept match that only its
/// <c>/ActualText</c> spells (#2607) stays on the page and is reported as no longer found.</para>
/// </remarks>
internal sealed class ReviewedRedaction
{
    // Rewriting a page rounds coordinates; a letter this close has not moved.
    private const double UnmovedTolerance = 0.5;
    private const int MinimumRestatedLength = 3;

    internal sealed class KeptMatch
    {
        public required int Page { get; init; }
        public required List<Letter> Letters { get; set; }
        public PdfDocumentRedactionExtensions.InteractiveOwner? Owner { get; set; }
        public bool Lost { get; set; }
    }

    internal sealed class Group(ReviewedTerm term)
    {
        public ReviewedTerm Term { get; } = term;
        public List<KeptMatch> Kept { get; } = [];
        public int Marked { get; set; }
        public RedactionReport? Report { get; set; }
    }

    private readonly PdfDocument _document;
    private readonly List<Group> _groups = [];

    // The visible page-content letters last seen on each page that holds a kept match.
    private readonly Dictionary<int, List<Letter>> _seen = [];

    private ReviewedRedaction(PdfDocument document) => _document = document;

    /// <summary>The terms, in order.</summary>
    public IReadOnlyList<ReviewedTerm> Terms => _groups.ConvertAll(g => g.Term);

    /// <summary>Resolve every kept match in the document as it is now. Changes nothing.</summary>
    public static ReviewedRedaction Prepare(PdfDocument document, IReadOnlyList<ReviewedTerm> terms)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(terms);
        var prepared = new ReviewedRedaction(document);
        foreach (var term in terms)
            prepared._groups.Add(prepared.Resolve(term));
        return prepared;
    }

    private Group Resolve(ReviewedTerm term)
    {
        var group = new Group(term);
        var owners = new HashSet<object>();
        for (var pageNumber = 1; pageNumber <= _document.PageCount; pageNumber++)
        {
            var wanted = term.Keep.Where(k => k.PageNumber == pageNumber).ToList();
            List<PdfDocumentRedactionExtensions.TextOccurrence> occurrences;
            IReadOnlyList<Letter> letters;
            try
            {
                var page = _document.GetPage(pageNumber);
                letters = page.Letters;
                occurrences = PdfDocumentRedactionExtensions.OccurrencesOn(page, letters, term.Term, term.Options);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                foreach (var _ in wanted) AddLost(group, pageNumber);
                continue;
            }

            var kept = new HashSet<PdfDocumentRedactionExtensions.TextOccurrence>(ReferenceEqualityComparer.Instance);
            foreach (var match in wanted)
            {
                var occurrence = Find(occurrences, match);
                if (occurrence == null) { AddLost(group, pageNumber); continue; }
                if (!kept.Add(occurrence)) continue;
                group.Kept.Add(new KeptMatch
                {
                    Page = pageNumber,
                    Letters = Visible(occurrence.Letters),
                    Owner = occurrence.Owner,
                });
                _seen.TryAdd(pageNumber, PageContent(letters));
            }
            foreach (var occurrence in occurrences)
                if ((occurrence.Owner == null || owners.Add(occurrence.Owner.Keys[0]))
                    && !kept.Contains(occurrence))
                    group.Marked++;
        }
        return group;
    }

    private static void AddLost(Group group, int pageNumber) =>
        group.Kept.Add(new KeptMatch { Page = pageNumber, Letters = [], Lost = true });

    // By order, checked against the box; by box when something else on the page changed since the review.
    private static PdfDocumentRedactionExtensions.TextOccurrence? Find(
        List<PdfDocumentRedactionExtensions.TextOccurrence> occurrences, FoundTextMatch match)
    {
        if (match.Boxes.Count == 0) return null;
        var centre = PdfDocumentRedactionExtensions.CentreOf(match.Boxes[0]);
        bool IsAt(PdfDocumentRedactionExtensions.TextOccurrence o) =>
            PdfDocumentRedactionExtensions.Near(o.Centre, centre, UnmovedTolerance);
        return match.Order >= 0 && match.Order < occurrences.Count && IsAt(occurrences[match.Order])
            ? occurrences[match.Order]
            : occurrences.Find(IsAt);
    }

    /// <summary>
    /// Areas were redacted since <see cref="Prepare"/>: find the kept matches again, also where the rest of a
    /// line moved. One that an area cut into is reported as lost.
    /// </summary>
    /// <param name="areas">Each area's page and rectangle, in content points of the page as it was then.</param>
    /// <param name="strategy">How the areas chose their letters.</param>
    public void FollowAreas(ILookup<int, PdfRectangle> areas, GlyphRemovalStrategy strategy)
    {
        foreach (var pageNumber in _seen.Keys.ToList())
        {
            var onPage = GlyphArea.Of(areas[pageNumber].Select(a => a.Normalize()).ToList());
            Follow(
                _document.GetPage(pageNumber),
                _seen[pageNumber].Where(l => onPage.Any(area => strategy.Selects(l, area))).ToList());
        }
    }

    /// <summary>The fields and comments any term kept, or null when nothing was kept.</summary>
    public KeptCarriers? AllKept()
    {
        var live = _groups.SelectMany(g => g.Kept).Where(k => !k.Lost).ToList();
        return live.Count == 0 ? null : new KeptCarriers(live.Where(k => k.Owner != null).SelectMany(k => k.Owner!.Keys));
    }

    /// <summary>Redact every term, in order.</summary>
    /// <param name="progress">Called with (pages done, pages to do), a page counting once per term.</param>
    public void Apply(Action<int, int>? progress = null)
    {
        var pages = _document.PageCount;
        for (var i = 0; i < _groups.Count; i++)
        {
            var done = i * pages;
            var group = _groups[i];
            var live = group.Kept.Where(k => !k.Lost).ToList();
            _document.RedactionLedger.Kept = live.Count == 0
                ? null
                : new KeptCarriers(live.Where(k => k.Owner != null).SelectMany(k => k.Owner!.Keys));
            try
            {
                group.Report = PdfDocumentRedactionExtensions.RedactReviewedTerm(
                    _document, group.Term.Term, group.Term.Options,
                    progress == null ? null : (page, _) => progress(done + page, _groups.Count * pages),
                    new Tracker(this, group));
            }
            finally
            {
                _document.RedactionLedger.Kept = null;
            }
        }
    }

    /// <summary>
    /// Read the finished document and say, term by term, what was removed, left and missed. Counts per page,
    /// because a later mark may have moved or removed a kept match.
    /// </summary>
    public IReadOnlyList<ReviewedTermOutcome> Verify()
    {
        var restated = new Lazy<List<string>>(() =>
            MarkedContentTextRecovery.Scan(_document).Select(hit => hit.Text).ToList());
        return _groups.ConvertAll(group =>
        {
            var (term, options) = (group.Term.Term, group.Term.Options);
            var left = new List<int>();
            var failed = new List<int>();
            var lost = new List<int>();
            var owners = new HashSet<object>();
            for (var pageNumber = 1; pageNumber <= _document.PageCount; pageNumber++)
            {
                List<PdfDocumentRedactionExtensions.TextOccurrence> found;
                try
                {
                    var page = _document.GetPage(pageNumber);
                    found = PdfDocumentRedactionExtensions.OccurrencesOn(page, page.Letters, term, options);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                {
                    failed.Add(pageNumber);   // a page that will not read again cannot be checked
                    continue;
                }

                // A kept field or comment is itself or gone; a kept word is one of the page's.
                var expected = 0;
                foreach (var kept in group.Kept.Where(k => k.Page == pageNumber))
                {
                    if (kept.Lost) lost.Add(pageNumber);
                    else if (kept.Owner is not { } owner) expected++;
                    else if (found.Exists(o => o.Owner != null && owner.Keys.Contains(o.Owner.Keys[0]))) left.Add(pageNumber);
                    else lost.Add(pageNumber);
                }
                var unexpected = found.Count(o => o.Owner == null
                    || (!group.Kept.Exists(k => !k.Lost && k.Owner != null && k.Owner.Keys.Contains(o.Owner.Keys[0]))
                        && owners.Add(o.Owner.Keys[0])));
                left.AddRange(Enumerable.Repeat(pageNumber, Math.Min(expected, unexpected)));
                failed.AddRange(Enumerable.Repeat(pageNumber, Math.Max(0, unexpected - expected)));
                lost.AddRange(Enumerable.Repeat(pageNumber, Math.Max(0, expected - unexpected)));
            }

            return new ReviewedTermOutcome(
                term,
                group.Report ?? throw new InvalidOperationException("Apply has not run."),
                group.Marked, left, failed, lost,
                term.Length < MinimumRestatedLength ? 0 : restated.Value.Count(text =>
                    TermMatch.Holds(text, [term], options.CaseSensitive, options.WholeWord, options.Separators)));
        });
    }

    /// <summary>What <c>RedactText</c>'s page loop asks while it redacts one of the terms.</summary>
    internal sealed class Tracker
    {
        private readonly ReviewedRedaction _review;
        private readonly Group _group;

        internal Tracker(ReviewedRedaction review, Group group) => (_review, _group) = (review, group);

        /// <summary>Whether the reviewer kept this match.</summary>
        public bool Keeps(
            int pageNumber, IReadOnlyList<Letter> match, PdfDocumentRedactionExtensions.InteractiveOwners owners)
        {
            if (!_group.Kept.Exists(k => !k.Lost && (k.Owner != null || k.Page == pageNumber))) return false;
            if (owners.Of(match) is { } owner)
                return _group.Kept.Exists(k => !k.Lost && k.Owner != null && k.Owner.Keys.Contains(owner.Keys[0]));
            // Every letter from one kept match: a term the removal put together from two is not kept.
            var letters = Visible(match);
            return letters.Count > 0 && _group.Kept.Exists(k =>
                !k.Lost && k.Owner == null && k.Page == pageNumber
                && letters.TrueForAll(l => k.Letters.Exists(m => ReferenceEquals(m, l))));
        }

        /// <summary>The page changed: find every term's kept matches again.</summary>
        /// <param name="page">The page.</param>
        /// <param name="removed">The letters the change was to remove.</param>
        public void Follow(PdfPage page, IReadOnlyCollection<Letter> removed) => _review.Follow(page, removed);
    }

    private void Follow(PdfPage page, IReadOnlyCollection<Letter> removed)
    {
        if (!_seen.TryGetValue(page.PageNumber, out var before)) return;
        var letters = page.Letters;
        var now = PageContent(letters);
        var gone = new HashSet<Letter>(removed, ReferenceEqualityComparer.Instance);
        var expected = before.Where(l => !gone.Contains(l)).ToList();
        var moved = new Dictionary<Letter, Letter>(ReferenceEqualityComparer.Instance);
        if (expected.Count == now.Count && !expected.Where((l, i) => l.Value != now[i].Value).Any())
            for (var i = 0; i < now.Count; i++) moved[expected[i]] = now[i];

        foreach (var kept in _groups.SelectMany(g => g.Kept).Where(k => k.Page == page.PageNumber && !k.Lost))
        {
            if (kept.Owner != null)
            {
                // Flattened into the page: the field's letters are page content now, where they were.
                if (letters.Any(l => PdfDocumentRedactionExtensions.IsInteractive(l) && IsUnmoved(kept.Letters[0], l))) continue;
                if (Unmoved(kept.Letters, now) is not { } stamped) continue;
                kept.Owner = null;
                kept.Letters = stamped;
                continue;
            }

            if (kept.Letters.Exists(gone.Contains)) kept.Lost = true;   // another term removed it
            else if (kept.Letters.TrueForAll(moved.ContainsKey)) kept.Letters = kept.Letters.ConvertAll(l => moved[l]);
            else if (Unmoved(kept.Letters, now) is { } same) kept.Letters = same;
            else kept.Lost = true;
        }
        _seen[page.PageNumber] = now;
    }

    private static List<Letter>? Unmoved(List<Letter> letters, List<Letter> now)
    {
        var all = new List<Letter>();
        foreach (var letter in letters)
        {
            var same = now.FindAll(l => IsUnmoved(letter, l));
            if (same.Count == 0) return null;
            all.AddRange(same);
        }
        return all;
    }

    private static bool IsUnmoved(Letter before, Letter now) =>
        before.Value == now.Value
        && PdfDocumentRedactionExtensions.Near(
            PdfDocumentRedactionExtensions.CentreOf(before.GlyphRectangle),
            PdfDocumentRedactionExtensions.CentreOf(now.GlyphRectangle), UnmovedTolerance);

    private static List<Letter> Visible(IEnumerable<Letter> letters) =>
        letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).ToList();

    private static List<Letter> PageContent(IEnumerable<Letter> letters) =>
        Visible(letters.Where(l => !PdfDocumentRedactionExtensions.IsInteractive(l)));
}

/// <summary>
/// The fields and comments the running redaction leaves as they are (#2567), on the document's ledger so every
/// scrubber sees them.
/// </summary>
internal sealed class KeptCarriers(IEnumerable<object> keys)
{
    private readonly HashSet<object> _keys = [.. keys];

    /// <summary>Whether <paramref name="dictionary"/> is a kept comment, field or widget.</summary>
    public bool Holds(PdfDictionary dictionary) => _keys.Contains(PdfDocumentRedactionExtensions.KeyOf(dictionary));
}
