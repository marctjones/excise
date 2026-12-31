using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Excise.App.Models;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.Redaction.Matching;
using Excise.Redaction;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// Manages the mark-then-apply redaction workflow.
/// Tracks pending and applied redactions.
/// </summary>
internal class RedactionWorkflowManager : ReactiveObject
{
    private readonly BatchCollection _pending = new();
    private readonly BatchCollection _applied = new();

    /// <summary>
    /// Redactions that have been marked but not yet applied
    /// </summary>
    public ObservableCollection<PendingRedaction> PendingRedactions => _pending;

    /// <summary>
    /// Redactions that have been applied and saved
    /// </summary>
    public ObservableCollection<PendingRedaction> AppliedRedactions => _applied;

    /// <summary>
    /// Number of pending redactions
    /// </summary>
    public int PendingCount => _pending.Count;

    /// <summary>
    /// Whether there are any pending redactions (issue #19 - button enable state)
    /// </summary>
    public bool HasPendingRedactions => _pending.Count > 0;

    /// <summary>
    /// Number of applied redactions
    /// </summary>
    public int AppliedCount => _applied.Count;

    public RedactionWorkflowManager()
    {
        _pending.CollectionChanged += (_, _) => RefreshEntries();
    }

    private RedactionPreferences _preferences = new();

    /// <summary>
    /// The user's redaction preferences (#1840): committed by replacing the
    /// record, never by editing one in place (the Preferences dialog edits its
    /// own copy). <see cref="RedactionPreferences.ToOptions"/> turns them into
    /// the engine's options.
    /// </summary>
    public RedactionPreferences Preferences
    {
        get => _preferences;
        set => this.RaiseAndSetIfChanged(ref _preferences, value);
    }

    /// <summary>
    /// The marks are being applied to a private copy (#2074). A mark or an edit made now would be left out of it.
    /// </summary>
    public bool IsApplying { get; set; }

    private readonly Dictionary<SearchTerm, PendingRedactionGroup> _groups = new();
    private IReadOnlyList<object> _entries = [];

    /// <summary>
    /// <see cref="PendingRedactions"/> as the Pending Redactions panel lists them (#2568): a drawn area is a
    /// <see cref="PendingRedaction"/>, and the marks of one search are one <see cref="PendingRedactionGroup"/>.
    /// </summary>
    public IReadOnlyList<object> Entries
    {
        get => _entries;
        private set => this.RaiseAndSetIfChanged(ref _entries, value);
    }

    /// <summary>Whether any mark came from a search.</summary>
    public bool HasGroups => _groups.Count > 0;

    private void RefreshEntries()
    {
        var entries = new List<object>();
        var marks = new Dictionary<SearchTerm, List<PendingRedaction>>();
        foreach (var pending in _pending)
        {
            if (pending.Match is not { } match)
            {
                entries.Add(pending);
                continue;
            }
            if (!marks.TryGetValue(match.Term, out var list))
            {
                marks[match.Term] = list = [];
                if (!_groups.TryGetValue(match.Term, out var group))
                    _groups[match.Term] = group = new PendingRedactionGroup(match.Term);
                entries.Add(group);
            }
            list.Add(pending);
        }
        foreach (var term in _groups.Keys.Except(marks.Keys).ToList())
            _groups.Remove(term);
        foreach (var (term, list) in marks)
            _groups[term].Marks = list;
        Entries = entries;
        this.RaisePropertyChanged(nameof(HasGroups));
    }

    /// <summary>
    /// Mark matches of one search (#2568). They join the marks of an earlier search for the same text by the
    /// same rules; a match already marked is not marked twice.
    /// </summary>
    /// <returns>How many are new.</returns>
    public int MarkMatches(SearchTerm term, IEnumerable<FoundTextMatch> matches)
    {
        var added = new List<PendingRedaction>();
        foreach (var match in matches)
        {
            if (match.Boxes.Count == 0 || _pending.Any(p => !p.IsOnRemovedPage && p.PageNumber == match.PageNumber
                    && p.Match is { } marked && marked.Term == term && marked.IsSameAs(match.Boxes, match.Place)))
                continue;
            added.Add(new PendingRedaction
            {
                PageNumber = match.PageNumber,
                PageIdentity = PageIdentityProvider?.Invoke(match.PageNumber),
                PageArea = PdfPageRect.FromContentPoints(match.PageNumber, match.Boxes[0]),
                PreviewText = match.Text,
                Match = new SearchMark(term, match.Boxes, match.Place, $"{match.Before}{match.Text}{match.After}".Trim()),
            });
        }
        if (added.Count > 0)
        {
            _pending.AddAll(added);
            RaisePendingChanged();
        }
        return added.Count;
    }

    /// <summary>Put back the marks of a recovered document (#2664), tied to the pages they are on.</summary>
    public void Restore(IEnumerable<PendingRedaction> marks)
    {
        var restored = marks.ToList();
        if (restored.Count == 0)
            return;
        foreach (var mark in restored)
            mark.PageIdentity = PageIdentityProvider?.Invoke(mark.PageNumber);
        _pending.AddAll(restored);
        RaisePendingChanged();
    }

    /// <summary>Mark several areas at once (#2687), each with its text; one already marked is not marked twice.</summary>
    /// <returns>How many are new.</returns>
    public int MarkAreas(IEnumerable<(PdfPageRect Area, string Text)> areas)
    {
        var known = _pending.Where(p => !p.IsOnRemovedPage).Select(p => p.PageArea).ToHashSet();
        var added = areas.Where(a => known.Add(a.Area)).Select(a => new PendingRedaction
        {
            PageNumber = a.Area.PageNumber,
            PageIdentity = PageIdentityProvider?.Invoke(a.Area.PageNumber),
            PageArea = a.Area,
            PreviewText = a.Text,
            MarkedTime = DateTime.Now,
        }).ToList();
        if (added.Count > 0)
        {
            _pending.AddAll(added);
            RaisePendingChanged();
        }
        return added.Count;
    }

    /// <summary>Remove every mark of one search.</summary>
    public void RemoveGroup(PendingRedactionGroup group)
    {
        ArgumentNullException.ThrowIfNull(group);
        _pending.RemoveAll(p => p.Match?.Term == group.Term);
        RaisePendingChanged();
    }

    private void RaisePendingChanged()
    {
        this.RaisePropertyChanged(nameof(PendingCount));
        this.RaisePropertyChanged(nameof(HasPendingRedactions));
        this.RaisePropertyChanged(nameof(PendingRedactions));
    }

    /// <summary>Changes many marks with one notification: each one redraws the page's outlines.</summary>
    private sealed class BatchCollection : ObservableCollection<PendingRedaction>
    {
        public void AddAll(IEnumerable<PendingRedaction> items) => Change(list => list.AddRange(items));

        public void RemoveAll(Predicate<PendingRedaction> match) => Change(list => list.RemoveAll(match));

        private void Change(Action<List<PendingRedaction>> change)
        {
            change((List<PendingRedaction>)Items);
            OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
            OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
            OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
        }
    }

    /// <summary>
    /// Looks up the page node currently at a 1-based page number, so a new mark can be tied to
    /// the page itself and not only to the number the page has today. Null: marks stay unanchored.
    /// </summary>
    public Func<int, PdfDictionary?>? PageIdentityProvider { get; set; }

    /// <summary>
    /// A drawn rectangle is in viewer coordinates, which mean something else once the page is
    /// rotated. Call just BEFORE rotating <paramref name="pageNumber"/>: the marks on it are
    /// kept in the page's own coordinates, so the rotation moves them with the text.
    /// </summary>
    public void FreezeToPageCoordinates(PdfDocument document, int pageNumber)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (pageNumber < 1 || pageNumber > document.PageCount)
            return;

        var page = document.Pages[pageNumber - 1];
        foreach (var pending in _pending)
        {
            if (pending.IsOnRemovedPage || pending.PageNumber != pageNumber ||
                pending.PageArea.Space == PdfCoordinateSpace.ContentPoints)
            {
                continue;
            }

            pending.PageArea = PdfCoordinateMapper.ToContentPoints(page, pending.PageArea);
        }
    }

    /// <summary>
    /// Re-read where each pending mark's page now sits. Call after anything that changes the page
    /// order or count (delete, move, insert, and the undo of each), so the marks, the red outlines
    /// and the Apply step all follow the pages.
    /// </summary>
    public void SyncPages(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        foreach (var pending in _pending)
        {
            var page = PendingRedactionPages.CurrentPageNumber(document, pending);
            pending.IsOnRemovedPage = page == 0;
            if (page == 0 || page == pending.PageNumber)
                continue;
            pending.PageNumber = page;
            pending.PageArea = PendingRedactionPages.OnPage(pending.PageArea, page);
        }

        this.RaisePropertyChanged(nameof(PendingRedactions));
        RefreshEntries(); // marks moved: list their new pages and redraw the outlines
    }

    /// <summary>
    /// A save reopened the file as <paramref name="saved"/>, the same pages in new objects. Tie each
    /// mark to its page there; otherwise it counts as on a removed page, and Apply skips it (#2617).
    /// </summary>
    public void DocumentSaved(PdfDocument saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        foreach (var pending in _pending)
        {
            if (pending.PageIdentity != null && !pending.IsOnRemovedPage
                && pending.PageNumber >= 1 && pending.PageNumber <= saved.PageCount)
                pending.PageIdentity = saved.Pages[pending.PageNumber - 1].Dictionary;
        }
    }

    /// <summary>
    /// Mark a page-scoped area for redaction (adds to pending list).
    /// <paramref name="fromTextSelection"/>: the area is a text selection (#1905).
    /// </summary>
    public void MarkArea(PdfPageRect area, string previewText, bool fromTextSelection = false)
    {
        var pending = new PendingRedaction
        {
            PageNumber = area.PageNumber,
            PageIdentity = PageIdentityProvider?.Invoke(area.PageNumber),
            PageArea = area,
            PreviewText = previewText,
            FromTextSelection = fromTextSelection,
            MarkedTime = DateTime.Now
        };

        _pending.Add(pending);
        this.RaisePropertyChanged(nameof(PendingCount));
        this.RaisePropertyChanged(nameof(HasPendingRedactions)); // Issue #19 button state
        this.RaisePropertyChanged(nameof(PendingRedactions)); // Force UI update
    }

    /// <summary>
    /// Remove a pending redaction by ID
    /// </summary>
    public bool RemovePending(Guid id)
    {
        var item = _pending.FirstOrDefault(p => p.Id == id);
        if (item != null)
        {
            _pending.Remove(item);
            this.RaisePropertyChanged(nameof(PendingCount));
            this.RaisePropertyChanged(nameof(HasPendingRedactions)); // Issue #19 button state
            return true;
        }
        return false;
    }

    /// <summary>
    /// Clear all pending redactions
    /// </summary>
    public void ClearPending()
    {
        _pending.Clear();
        this.RaisePropertyChanged(nameof(PendingCount));
        this.RaisePropertyChanged(nameof(HasPendingRedactions)); // Issue #19 button state
    }

    /// <summary>
    /// Move all pending redactions to applied (after successful save)
    /// </summary>
    public void MoveToApplied()
    {
        _applied.AddAll([.. _pending]);
        _pending.Clear();
        this.RaisePropertyChanged(nameof(PendingCount));
        this.RaisePropertyChanged(nameof(HasPendingRedactions)); // Issue #19 button state
        this.RaisePropertyChanged(nameof(AppliedCount));
    }

    /// <summary>
    /// Get pending redactions for a specific page
    /// </summary>
    public IEnumerable<PendingRedaction> GetPendingForPage(int pageNumber)
    {
        return _pending.Where(p => !p.IsOnRemovedPage && p.PageNumber == pageNumber);
    }

    /// <summary>
    /// Get applied redactions for a specific page
    /// </summary>
    public IEnumerable<PendingRedaction> GetAppliedForPage(int pageNumber)
    {
        return _applied.Where(a => a.PageNumber == pageNumber);
    }

    /// <summary>
    /// Clear all state (e.g., when closing document)
    /// </summary>
    public void Reset()
    {
        _pending.Clear();
        _applied.Clear();
        this.RaisePropertyChanged(nameof(PendingCount));
        this.RaisePropertyChanged(nameof(HasPendingRedactions)); // Issue #19 button state
        this.RaisePropertyChanged(nameof(AppliedCount));
    }
}
