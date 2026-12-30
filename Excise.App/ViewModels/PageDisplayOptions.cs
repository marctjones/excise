using System;
using System.Reactive;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// What the viewer draws besides the content every reader shows: comments, form fields, and what is hidden in
/// the file. The View menu's choices; nothing here changes the document or an export.
/// </summary>
internal sealed class PageDisplayOptions : ViewModelBase
{
    private readonly PageTool _tool;
    private readonly RedactionWorkflowManager _redactions;
    private bool _areAnnotationsVisible = true;
    private bool _areCommentAnnotationsVisible = true;
    private bool _areFieldAndLinkAnnotationsVisible = true;
    private bool _isAnnotationAuditModeEnabled;
    private bool _isExtendedContentViewEnabled;
    private bool _areFormFieldsHighlighted;
    private bool _isDarkPages;

    internal PageDisplayOptions(PageTool tool, RedactionWorkflowManager redactions)
    {
        _tool = tool;
        _redactions = redactions;
        tool.Changed += (_, previous) =>
        {
            if (previous == ActiveTool.Redaction || tool.Is(ActiveTool.Redaction))
            {
                this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
                this.RaisePropertyChanged(nameof(ShowsDarkPages));
            }
        };
        redactions.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RedactionWorkflowManager.HasPendingRedactions))
                this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
        };
        ToggleDarkPagesCommand = ReactiveCommand.Create(() => { IsDarkPages = !IsDarkPages; });
        ToggleAnnotationsCommand = ReactiveCommand.Create(ToggleAnnotationsVisible);
        ToggleCommentAnnotationsCommand = ReactiveCommand.Create(ToggleCommentAnnotationsVisible);
        ToggleFieldAndLinkAnnotationsCommand = ReactiveCommand.Create(ToggleFieldAndLinkAnnotationsVisible);
        ToggleAnnotationAuditModeCommand = ReactiveCommand.Create(ToggleAnnotationAuditMode);
        ToggleExtendedContentViewCommand = ReactiveCommand.Create(ToggleExtendedContentView);
        ToggleFormFieldHighlightingCommand = ReactiveCommand.Create(ToggleFormFieldHighlighting);
    }

    public ReactiveCommand<Unit, Unit> ToggleDarkPagesCommand { get; }

    /// <summary>Show or hide the page's annotations (#1022).</summary>
    public ReactiveCommand<Unit, Unit> ToggleAnnotationsCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleCommentAnnotationsCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleFieldAndLinkAnnotationsCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleAnnotationAuditModeCommand { get; }

    /// <summary>#2088 — View ▸ Show Extended Layer Content.</summary>
    public ReactiveCommand<Unit, Unit> ToggleExtendedContentViewCommand { get; }

    public ReactiveCommand<Unit, Unit> ToggleFormFieldHighlightingCommand { get; }

    /// <summary>
    /// View ▸ Dark Pages (#2316): light text on a dark page, for reading at night. It changes only what
    /// the screen shows; printing, exports and the file keep the document's colours. The reader's choice,
    /// kept in window.json.
    /// </summary>
    public bool IsDarkPages
    {
        get => _isDarkPages;
        internal set
        {
            this.RaiseAndSetIfChanged(ref _isDarkPages, value);
            this.RaisePropertyChanged(nameof(ShowsDarkPages));
        }
    }

    /// <summary>
    /// What the viewer shows. Redaction mode shows the document's own colours, so the marks are
    /// judged against the page that will be saved.
    /// </summary>
    public bool ShowsDarkPages => IsDarkPages && !_tool.Is(ActiveTool.Redaction);

    /// <summary>
    /// Whether the page's annotations are drawn. Default true, which is what
    /// every conforming viewer does (§12.5) and what five of the six reference
    /// renderers do by default.
    ///
    /// Off is not a fidelity setting — it answers a different question: what is
    /// IN the page content stream, versus what is overlaid on top of it. That
    /// distinction is the whole point for a redaction tool, because a FreeText
    /// annotation looks like page content and is not, and a Widget's value is
    /// real text living outside the content stream entirely.
    /// </summary>
    public bool AreAnnotationsVisible
    {
        get => _areAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areAnnotationsVisible, value);
    }

    public void ToggleAnnotationsVisible() =>
        AreAnnotationsVisible = !AreAnnotationsVisible;

    /// <summary>
    /// Show COMMENT annotations — notes, FreeText, text markup, shapes, Ink,
    /// Stamp, FileAttachment, Caret (#1021).
    /// </summary>
    /// <remarks>
    /// Two groups rather than one switch or twenty-three: for a redaction tool
    /// the split that matters is "content I must decide about" against "review
    /// markup I may want out of the way". A field's VALUE is content; a
    /// reviewer's sticky note is not.
    /// </remarks>
    public bool AreCommentAnnotationsVisible
    {
        get => _areCommentAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areCommentAnnotationsVisible, value);
    }

    public void ToggleCommentAnnotationsVisible() =>
        AreCommentAnnotationsVisible = !AreCommentAnnotationsVisible;

    /// <summary>Show form fields and links (#1021).</summary>
    public bool AreFieldAndLinkAnnotationsVisible
    {
        get => _areFieldAndLinkAnnotationsVisible;
        set => this.RaiseAndSetIfChanged(ref _areFieldAndLinkAnnotationsVisible, value);
    }

    public void ToggleFieldAndLinkAnnotationsVisible() =>
        AreFieldAndLinkAnnotationsVisible = !AreFieldAndLinkAnnotationsVisible;

    /// <summary>
    /// AUDIT MODE: reveal annotations that <c>/F</c> Hidden or NoView
    /// suppresses (§12.5.3).
    /// </summary>
    /// <remarks>
    /// ⚠️ OFF by default and deliberately NOT one of the visibility toggles: it
    /// renders what no conforming viewer shows. It exists because "there is
    /// something here the viewer is not showing you" is what a person redacting
    /// a document needs to know. It must never affect an export.
    /// </remarks>
    public bool IsAnnotationAuditModeEnabled
    {
        get => _isAnnotationAuditModeEnabled;
        set => this.RaiseAndSetIfChanged(ref _isAnnotationAuditModeEnabled, value);
    }

    public void ToggleAnnotationAuditMode() =>
        IsAnnotationAuditModeEnabled = !IsAnnotationAuditModeEnabled;

    /// <summary>
    /// View ▸ Show Extended Layer Content (#2088): the user's choice to paint optional
    /// content that any reading of a form XObject's unbalanced marked content paints.
    /// </summary>
    /// <remarks>
    /// OFF by default: the default view follows ISO 32000-2 §14.6, as Poppler and PDFium
    /// do. MuPDF and Ghostscript read the same file differently and paint more. The viewer
    /// is bound to <see cref="ShowsExtendedOptionalContent"/>, not to this.
    /// </remarks>
    public bool IsExtendedContentViewEnabled
    {
        get => _isExtendedContentViewEnabled;
        set
        {
            if (_isExtendedContentViewEnabled == value)
                return;
            this.RaiseAndSetIfChanged(ref _isExtendedContentViewEnabled, value);
            this.RaisePropertyChanged(nameof(ShowsExtendedOptionalContent));
        }
    }

    public void ToggleExtendedContentView() =>
        IsExtendedContentViewEnabled = !IsExtendedContentViewEnabled;

    /// <summary>
    /// What the viewer renders (#2088): the extended view when the user asked for it, and
    /// ALWAYS while redactions are being marked or reviewed, whatever the toggle says, so a
    /// reviewer never misses text another viewer would show a recipient. That is redaction
    /// mode, and also any pending mark: Redact Selection marks outside the mode, and marks
    /// outlive it until they are applied or cleared.
    /// </summary>
    public bool ShowsExtendedOptionalContent =>
        IsExtendedContentViewEnabled || _tool.Is(ActiveTool.Redaction) || _redactions.HasPendingRedactions;

    /// <summary>
    /// Tint fillable form fields — Acrobat's "Highlight Existing Fields".
    /// </summary>
    /// <remarks>
    /// ⚠️ OFF by default. Viewer chrome, not page content: a redaction tool must
    /// be able to show the page as it really is, and this must never reach an
    /// exported raster (#1005).
    /// </remarks>
    public bool AreFormFieldsHighlighted
    {
        get => _areFormFieldsHighlighted;
        set => this.RaiseAndSetIfChanged(ref _areFormFieldsHighlighted, value);
    }

    public void ToggleFormFieldHighlighting() =>
        AreFormFieldsHighlighted = !AreFormFieldsHighlighted;
}
