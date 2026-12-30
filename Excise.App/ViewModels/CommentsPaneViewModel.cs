using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reactive;
using System.Text;
using System.Threading.Tasks;
using Excise.Annotations;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Services.Host;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The sidebar's Comments pane (#2372): the document's comments with their replies, filtered and
/// sorted; choosing one goes to it; reply, set its status, delete it, or copy the list as text.
/// </summary>
internal sealed class CommentsPaneViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly AnnotationWorkflowService _annotationWorkflow;
    private readonly ITextClipboard _clipboard;
    private readonly ToastService _toastService;
    private readonly ICommentsPaneHost _host;

    /// <summary>Every comment's rows, in document order.</summary>
    private IReadOnlyList<IReadOnlyList<CommentEntry>> _threads = [];

    public CommentsPaneViewModel(
        ILogger logger,
        PdfDocumentService documentService,
        AnnotationWorkflowService annotationWorkflow,
        ITextClipboard clipboard,
        ToastService toastService,
        ICommentsPaneHost host,
        DocumentLifecycle lifecycle)
    {
        _logger = logger;
        _documentService = documentService;
        _annotationWorkflow = annotationWorkflow;
        _clipboard = clipboard;
        _toastService = toastService;
        _host = host;
        lifecycle.Closing += (_, _) => Clear();

        ReplyCommand = ReactiveCommand.Create(Reply);
        SetStateCommand = ReactiveCommand.Create<PdfReviewState>(SetState);
        DeleteCommand = ReactiveCommand.CreateFromTask(DeleteAsync);
        CopyTextCommand = ReactiveCommand.CreateFromTask(CopyTextAsync);
        CopyAllCommand = ReactiveCommand.CreateFromTask(CopyAllAsync);
        SortCommand = ReactiveCommand.Create<bool>(newestFirst => IsNewestFirst = newestFirst);
    }

    public ReactiveCommand<Unit, Unit> ReplyCommand { get; }
    public ReactiveCommand<PdfReviewState, Unit> SetStateCommand { get; }
    public ReactiveCommand<Unit, Unit> DeleteCommand { get; }
    public ReactiveCommand<Unit, Unit> CopyTextCommand { get; }
    public ReactiveCommand<Unit, Unit> CopyAllCommand { get; }

    /// <summary>Sort by page (false) or newest first (true).</summary>
    public ReactiveCommand<bool, Unit> SortCommand { get; }

    private IReadOnlyList<CommentEntry> _rows = [];

    /// <summary>The rows shown: comments that pass the filter, each followed by its replies.</summary>
    public IReadOnlyList<CommentEntry> Rows
    {
        get => _rows;
        private set => this.RaiseAndSetIfChanged(ref _rows, value);
    }

    /// <summary>Whether the document has any comment; the sidebar offers the pane only then.</summary>
    public bool HasComments => _threads.Count > 0;

    /// <summary>How many comments there are, or how many of them the filter leaves. Replies are not counted.</summary>
    public string CountText
    {
        get
        {
            var shown = Rows.Count(r => !r.IsReply);
            return shown == _threads.Count
                ? shown.ToString(CultureInfo.CurrentCulture)
                : UiText.Format(Strings.Of, shown, _threads.Count);
        }
    }

    /// <summary>The filter leaves nothing.</summary>
    public bool HasNoMatches => HasComments && Rows.Count == 0;

    private string _filter = string.Empty;

    /// <summary>Words to look for in a comment's author, text, kind, status or page; empty shows all.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            this.RaiseAndSetIfChanged(ref _filter, value ?? string.Empty);
            RebuildRows();
        }
    }

    private bool _isNewestFirst;

    /// <summary>Newest comment first, by the latest date in its thread; otherwise in page order.</summary>
    public bool IsNewestFirst
    {
        get => _isNewestFirst;
        set
        {
            this.RaiseAndSetIfChanged(ref _isNewestFirst, value);
            RebuildRows();
        }
    }

    private CommentEntry? _selected;

    /// <summary>The chosen row. Choosing one goes to its page and brings it into view.</summary>
    public CommentEntry? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected))
                return;
            // A reply half typed belongs to the comment it was typed under.
            if (value?.Locator != _selected?.Locator)
                ReplyText = string.Empty;
            SetSelected(value);
            RevealSelected();
        }
    }

    public bool HasSelection => _selected != null;

    /// <summary>What the viewer marks: the chosen comment's place on its page.</summary>
    public PdfPageRect? SelectedArea => _selected?.Area;

    /// <summary>The viewer should scroll this place into view.</summary>
    public event EventHandler<PdfPageRect>? RevealRequested;

    private string _replyText = string.Empty;

    /// <summary>The reply being typed under the list.</summary>
    public string ReplyText
    {
        get => _replyText;
        set
        {
            this.RaiseAndSetIfChanged(ref _replyText, value ?? string.Empty);
            this.RaisePropertyChanged(nameof(CanReply));
        }
    }

    public bool CanReply => HasSelection && !string.IsNullOrWhiteSpace(ReplyText);

    /// <summary>Show what was read from the document, keeping the chosen comment chosen without going to it again.</summary>
    internal void Show(IReadOnlyList<PdfComment> comments)
    {
        if (comments.Count == 0 && !HasComments)
            return;
        _threads = comments.Select(CommentEntry.RowsOf).ToList();
        RebuildRows();
        this.RaisePropertyChanged(nameof(HasComments));
    }

    /// <summary>Go to the chosen comment, also when it is chosen already and the reader has scrolled away.</summary>
    public void RevealSelected()
    {
        if (_selected is not { } entry || entry.PageNumber > _documentService.PageCount)
            return;
        _host.JumpToPage(entry.PageNumber - 1);
        RevealRequested?.Invoke(this, entry.Area);
    }

    private void Clear()
    {
        _threads = [];
        SetSelected(null);
        ReplyText = string.Empty;
        _filter = string.Empty;
        this.RaisePropertyChanged(nameof(Filter));
        RebuildRows();
        this.RaisePropertyChanged(nameof(HasComments));
    }

    private void SetSelected(CommentEntry? entry)
    {
        _selected = entry;
        this.RaisePropertyChanged(nameof(Selected));
        this.RaisePropertyChanged(nameof(HasSelection));
        this.RaisePropertyChanged(nameof(SelectedArea));
        this.RaisePropertyChanged(nameof(CanReply));
    }

    private void RebuildRows()
    {
        var words = _filter.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var threads = words.Length == 0 ? _threads : _threads.Where(t => t.Any(row => row.Matches(words)));
        if (_isNewestFirst)
            threads = threads.OrderByDescending(t => t.Max(row => row.Date) ?? DateTimeOffset.MinValue);

        // Replacing the rows makes the list box drop its selection through the binding, so the
        // choice is taken before and put back after.
        var chosen = _selected?.Locator;
        var rows = threads.SelectMany(t => t).ToList();
        SetSelected(null);
        Rows = rows;
        if (chosen != null)
            SetSelected(rows.FirstOrDefault(r => IsSamePlace(r.Locator, chosen)));
        this.RaisePropertyChanged(nameof(CountText));
        this.RaisePropertyChanged(nameof(HasNoMatches));
    }

    /// <summary>The same annotation, also when an edit earlier on the page moved it up or down the list.</summary>
    private static bool IsSamePlace(PdfAnnotationLocator a, PdfAnnotationLocator b) =>
        a == b || (a.Name != null && a.Name == b.Name && a.PageNumber == b.PageNumber);

    private void Reply()
    {
        var text = ReplyText.Trim();
        if (text.Length == 0 || _selected is not { } entry)
            return;
        if (AddToSelected(entry, Strings.ReplyToComment, Strings.ReplyingToAComment,
                () => _annotationWorkflow.AddReply(entry.Locator, text)))
        {
            ReplyText = string.Empty;
        }
    }

    private void SetState(PdfReviewState state)
    {
        if (_selected is { } entry && entry.State != state)
            AddToSelected(entry, Strings.SetCommentStatus, Strings.SettingACommentsStatus,
                () => _annotationWorkflow.SetReviewState(entry.Locator, state));
    }

    private bool AddToSelected(CommentEntry entry, string description, string permissionText, Func<PdfAnnotation> add)
    {
        if (!_host.EnsureDocumentPermission(DocumentAction.Annotate, permissionText))
            return false;
        try
        {
            _host.CommentAdded(description, entry.PageNumber, add(), add);
            return true;
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Action} failed", description);
            _toastService.ShowError(Strings.CouldNotChangeTheComment, ex.Message);
            return false;
        }
#pragma warning restore CA1031
    }

    private Task DeleteAsync() =>
        _selected is { } entry
        && _documentService.GetCurrentDocument() is { } document
        && entry.Locator.Find(document) is { } annotation
            ? _host.DeleteAnnotationAsync(entry.PageNumber, annotation)
            : Task.CompletedTask;

    private Task CopyTextAsync() =>
        _selected is { HasText: true } entry ? CopyAsync(entry.Text, Strings.CommentCopied) : Task.CompletedTask;

    private Task CopyAllAsync() => Rows.Count == 0 ? Task.CompletedTask : CopyAsync(AsText(), Strings.CommentsCopied);

    private async Task CopyAsync(string text, string done)
    {
        if (!_host.EnsureDocumentPermission(DocumentAction.Extract, Strings.CopyingComments))
            return;
        if (await _clipboard.SetTextAsync(new CopiedText(text, null)))
            _toastService.ShowSuccess(done);
        else
            _toastService.ShowError(Strings.CouldNotCopy, Strings.TheClipboardIsNotAvailable);
    }

    /// <summary>The rows shown, as plain text for an e-mail: a line per comment, its text and replies indented.</summary>
    internal string AsText()
    {
        var text = new StringBuilder();
        foreach (var row in Rows)
        {
            if (!row.IsReply && text.Length > 0)
                text.AppendLine();
            var indent = row.IsReply ? "    " : string.Empty;
            text.Append(indent);
            if (!row.IsReply)
                text.Append(UiText.Format(Strings.Page8, row.PageNumber) + " ");
            text.Append(row.Heading);
            if (row.HasDetail)
                text.Append(CultureInfo.CurrentCulture, $" ({row.DetailText})");
            text.AppendLine();
            if (row.HasText)
                foreach (var line in row.Text.Split('\n'))
                    text.Append(indent).Append("  ").AppendLine(line);
        }
        return text.ToString();
    }
}
