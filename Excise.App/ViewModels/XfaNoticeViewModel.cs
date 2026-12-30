using System;
using System.Collections.Generic;
using System.Linq;
using Excise.App.Services;
using Excise.Core.Document;
using Excise.App.Models;
using Excise.Core.Xfa;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// #1547: tell the user when a document is an XFA form, and what excise shows
/// of it.
/// </summary>
/// <remarks>
/// A dynamic XFA form holds only a placeholder page ("Please wait...") for
/// viewers without an XFA engine. Since phase 2 excise lays the form out on
/// open (<see cref="Services.PdfDocumentService.XfaLayout"/>); the banner then
/// says what runs of its scripts. When the layout fails the placeholder stays
/// and so does the phase-1 warning. The notice is a persistent, closable
/// banner rather than a toast, because what it explains stays on screen.
/// Split out of <c>MainWindowViewModel</c> (#2150); the main view-model keeps forwarding
/// members with the same names, so bindings are unchanged. It takes the form from
/// <see cref="OpenDocument"/>.
/// </remarks>
internal sealed class XfaNoticeViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly ToastService _toastService;
    private readonly OpenDocument _document;

    public XfaNoticeViewModel(
        ILogger logger, PdfDocumentService documentService, ToastService toastService, OpenDocument openDocument,
        DocumentLifecycle? lifecycle = null)
    {
        _logger = logger;
        _documentService = documentService;
        _toastService = toastService;
        _document = openDocument;
        if (lifecycle != null)
            lifecycle.Closing += (_, _) => ClearXfaNotice();
    }

    internal static string DynamicXfaNoticeTitle => Strings.ThisPDFIsADynamicXFA;
    internal static string DynamicXfaNoticeMessage =>
        Strings.ExciseCantDisplayThisKindOf;
    /// <summary>#2630: the layout ran out of time, which another application may still manage.</summary>
    internal static string TooSlowXfaNoticeMessage =>
        Strings.ThisFormTookTooLongTo;
    internal static string LaidOutXfaNoticeTitle => Strings.ThisPDFIsADynamicXFA;
    private static string LaidOutXfaNoticeBase =>
        Strings.ExciseShowsTheFormsLayoutAnd;
    private static string IncompleteXfaNoticeBase =>
        Strings.ExciseDetectedLayoutOmissionsOrFailed;
    /// <summary>#2030 (S3): the form was laid out in this session, so its fields can be filled.</summary>
    internal static string FillableXfaNoticeSentence =>
        " " + Strings.YouCanFillItsFieldsHere;
    /// <summary>
    /// #2031: a form excise saved reopens fillable; this is for one that could not be made fillable again
    /// (pages added or removed since, an older excise laid it out). The field tooltips say why.
    /// </summary>
    internal static string SavedCopyXfaNoticeSentence =>
        " " + Strings.ExciseSavedThisCopyOfThe;
    /// <summary>#2640: the form cannot be finished here, however much of it can be typed in.</summary>
    internal static string CannotCompleteXfaNoticeTitle => Strings.ThisFormCantBeCompletedIn;
    internal static string MissingSectionsXfaNoticeSentence =>
        Strings.TheFormsScriptsAddSectionsOr;
    private static string CompleteInAcrobatSentence =>
        " " + Strings.UseAdobeAcrobatReaderToComplete;
    internal static string LaidOutXfaNoticeMessage => LaidOutXfaNoticeBase + FillableXfaNoticeSentence;
    internal static string LaidOutSavedCopyXfaNoticeMessage => LaidOutXfaNoticeBase + SavedCopyXfaNoticeSentence;
    internal static string IncompleteXfaNoticeTitle => Strings.ThisXFAFormMayBeIncomplete;
    internal static string IncompleteXfaNoticeMessage => IncompleteXfaNoticeBase + FillableXfaNoticeSentence;
    /// <summary>#2024: appended when the laid-out form is certified; every save removes the certification.</summary>
    internal static string CertifiedXfaNoticeSuffix =>
        " " + Strings.ThisFormIsCertifiedByIts;
    /// <summary>#2024: the toast after a save that removed a certification.</summary>
    internal static string CertificationRemovedToastTitle => Strings.CertificationRemovedFromTheSavedCopy;
    /// <summary>#2385: the document could not be classified, so no banner explains a placeholder page.</summary>
    internal static string XfaDetectionFailedToastTitle => Strings.CouldntCheckWhetherThisPDFIs;
    internal static string XfaDetectionFailedToastMessage =>
        Strings.IfItShowsOnlyAPlease;
    internal static string StaticXfaNoticeTitle => Strings.ThisFormAlsoContainsXFAData;
    internal static string StaticXfaNoticeMessage =>
        Strings.ExciseFillsTheStandardFormFields;

    internal static string StaleAnswersToastTitle => Strings.TheFormsXFACopyMayStill;

    private PdfXfaFormKind _xfaFormKind;
    private bool _isXfaFormLaidOut;
    private bool _isXfaNoticeOpen;
    private bool _hasXfaLayoutWarnings;
    private bool _xfaCertificationRemovedOnSave;
    private bool _isXfaFormFillable;
    private string? _whyNotCompletable;

    /// <summary>The open document's XFA classification.</summary>
    public PdfXfaFormKind XfaFormKind
    {
        get => _xfaFormKind;
        private set
        {
            this.RaiseAndSetIfChanged(ref _xfaFormKind, value);
            this.RaisePropertyChanged(nameof(XfaNoticeTitle));
            this.RaisePropertyChanged(nameof(XfaNoticeMessage));
            this.RaisePropertyChanged(nameof(XfaNoticeSeverity));
        }
    }

    /// <summary>
    /// Whether the pages on screen are excise's layout of the dynamic XFA form
    /// rather than the document's placeholder pages.
    /// </summary>
    public bool IsXfaFormLaidOut
    {
        get => _isXfaFormLaidOut;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isXfaFormLaidOut, value);
            this.RaisePropertyChanged(nameof(XfaNoticeTitle));
            this.RaisePropertyChanged(nameof(XfaNoticeMessage));
            this.RaisePropertyChanged(nameof(XfaNoticeSeverity));
        }
    }

    /// <summary>Whether the XFA banner is showing. The banner's close button clears it.</summary>
    public bool IsXfaNoticeOpen
    {
        get => _isXfaNoticeOpen;
        set => this.RaiseAndSetIfChanged(ref _isXfaNoticeOpen, value);
    }

    /// <summary>#1824: layout success does not mean all form content is shown.</summary>
    public bool HasXfaLayoutWarnings
    {
        get => _hasXfaLayoutWarnings;
        private set
        {
            this.RaiseAndSetIfChanged(ref _hasXfaLayoutWarnings, value);
            this.RaisePropertyChanged(nameof(XfaNoticeTitle));
            this.RaisePropertyChanged(nameof(XfaNoticeMessage));
            this.RaisePropertyChanged(nameof(XfaNoticeSeverity));
        }
    }

    public string XfaNoticeTitle => _xfaFormKind switch
    {
        PdfXfaFormKind.Dynamic when _whyNotCompletable != null => CannotCompleteXfaNoticeTitle,
        PdfXfaFormKind.Dynamic when _isXfaFormLaidOut && _hasXfaLayoutWarnings => IncompleteXfaNoticeTitle,
        PdfXfaFormKind.Dynamic when _isXfaFormLaidOut => LaidOutXfaNoticeTitle,
        PdfXfaFormKind.Dynamic => DynamicXfaNoticeTitle,
        PdfXfaFormKind.Static => StaticXfaNoticeTitle,
        _ => string.Empty,
    };

    public string XfaNoticeMessage => _xfaFormKind switch
    {
        PdfXfaFormKind.Dynamic when _whyNotCompletable is { } why => why + CompleteInAcrobatSentence + CertifiedSuffix,
        PdfXfaFormKind.Dynamic when _isXfaFormLaidOut && _hasXfaLayoutWarnings => IncompleteXfaNoticeBase + FillSentence + CertifiedSuffix,
        PdfXfaFormKind.Dynamic when _isXfaFormLaidOut => LaidOutXfaNoticeBase + FillSentence + CertifiedSuffix,
        PdfXfaFormKind.Dynamic => _documentService.XfaLayout?.TimedOut == true ? TooSlowXfaNoticeMessage : DynamicXfaNoticeMessage,
        PdfXfaFormKind.Static => StaticXfaNoticeMessage,
        _ => string.Empty,
    };

    private string FillSentence => _isXfaFormFillable ? FillableXfaNoticeSentence : SavedCopyXfaNoticeSentence;

    private string CertifiedSuffix => _xfaCertificationRemovedOnSave ? CertifiedXfaNoticeSuffix : string.Empty;

    public NoticeSeverity XfaNoticeSeverity => _xfaFormKind == PdfXfaFormKind.Dynamic
        && (!_isXfaFormLaidOut || _hasXfaLayoutWarnings || _whyNotCompletable != null)
        ? NoticeSeverity.Warning
        : NoticeSeverity.Informational;

    /// <summary>Classify the open document and show or hide the banner.</summary>
    internal void RefreshXfaNotice()
    {
        var kind = PdfXfaFormKind.None;
        if (_document.Pdf is { } document)
        {
            try
            {
                kind = document.DetectXfaForm();
            }
            catch (Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
            {
                // A notice must never stop a document opening. #2385: but a dynamic form
                // whose detection failed opens on its placeholder page, so say why.
                _logger.LogWarning(ex, "XFA detection failed");
                _toastService.ShowWarning(XfaDetectionFailedToastTitle, XfaDetectionFailedToastMessage);
            }
        }

        IsXfaFormLaidOut = kind == PdfXfaFormKind.Dynamic
            && _documentService.XfaLayout is { ShowsForm: true };
        RefreshWarnings();
        _xfaCertificationRemovedOnSave = IsXfaFormLaidOut
            && _documentService.XfaLayout is { CertificationRemovedOnSave: true };
        // #2030: the form was laid out on open, or (#2031) a copy excise saved was made fillable again on
        // open, so PdfField.SetValue can fill it.
        _isXfaFormFillable = IsXfaFormLaidOut && _document.Pdf?.XfaFillSession != null;
        _whyNotCompletable = _isXfaFormFillable ? WhyNotCompletable(_documentService.XfaLayout!) : null;
        this.RaisePropertyChanged(nameof(XfaNoticeMessage));
        XfaFormKind = kind;
        IsXfaNoticeOpen = kind != PdfXfaFormKind.None;
        if (kind != PdfXfaFormKind.None)
            _logger.LogInformation("Document is a {Kind} XFA form", kind);
        // #2754: what its scripts say as it opens.
        if (IsXfaFormLaidOut && FormFieldActions.Shown(_documentService.XfaLayout?.ScriptMessages) is { Count: > 0 } messages)
            _toastService.ShowInfo(FormFieldActions.FormMessageToastTitle, string.Join(Environment.NewLine, messages));
    }

    /// <summary>
    /// Whether the form shown lacks content or a calculation failed. The calculations run again with every
    /// fill (#2689), so what they said when the form opened does not stand.
    /// </summary>
    internal void RefreshWarnings()
    {
        HasXfaLayoutWarnings = IsXfaFormLaidOut && _documentService.XfaLayout is { } layout
            && (_document.Pdf?.XfaFillSession is { } session
                ? session.CalculationProblems.Count > 0
                    || layout.Omissions.Any(o => !o.StartsWith(Excise.Core.Xfa.XfaReport.LimitNote, StringComparison.Ordinal))
                : layout.Omissions.Count > 0 || layout.ScriptFailures.Count > 0);
    }

    /// <summary>
    /// #2640: why the form cannot be finished here, or null. Scripts that add sections do not run, and a form
    /// can wait for a script to unlock its fields: filling the few that are open does not complete either.
    /// </summary>
    internal static string? WhyNotCompletable(Excise.Core.Xfa.XfaLayoutResult layout)
    {
        // What a person would fill: not buttons, and not the values the form works out itself.
        var fields = layout.Fields.Where(f => f.PageIndex >= 0 && !f.InPageArea && !f.CalculateBlocksUserValue
            && f.UiKind is not ("exclGroup" or "button" or "barcode" or "signature" or "imageEdit")).ToList();
        var open = fields.Count(f => f.Editable);
        // Forms people do fill keep up to half their fields locked until an answer opens them.
        var locked = open * 10 < fields.Count
            ? open == 0
                ? Strings.NoneOfTheFormsFieldsCan
                : UiText.Format(Strings.OnlyOfTheFormsFieldsCan, open, fields.Count)
            : null;
        return layout.ScriptsAddSections
            ? locked is null ? MissingSectionsXfaNoticeSentence : MissingSectionsXfaNoticeSentence + " " + locked
            : locked;
    }

    /// <summary>
    /// #2024: say what a save removed of the form's certification (the strip runs inside the save,
    /// see <see cref="Excise.Core.Signatures.CertificationStripper"/>). Nothing when nothing was removed.
    /// </summary>
    internal void ReportCertificationRemovals(IReadOnlyList<string>? removals)
    {
        var lines = Excise.Core.Signatures.CertificationStripper.Describe(removals).ToList();
        if (lines.Count == 0)
            return;
        // The document on screen, reloaded or stripped in place, is no longer certified.
        _xfaCertificationRemovedOnSave = false;
        this.RaisePropertyChanged(nameof(XfaNoticeMessage));
        _logger.LogInformation("Save removed the certification: {Removals}", string.Join("; ", lines.Skip(1)));
        _toastService.ShowWarning(CertificationRemovedToastTitle, string.Join(Environment.NewLine, lines));
    }

    /// <summary>List the answers whose XFA copy still holds an older value, as the static form's banner promises.</summary>
    internal void ReportStaleAnswers(IReadOnlyList<string> notes)
    {
        const int shown = 5;
        if (notes.Count == 0)
            return;
        _logger.LogWarning("The XFA copy of some answers was not updated: {Notes}", string.Join("; ", notes));
        var lines = notes.Count > shown ? notes.Take(shown).Append(UiText.Format(Strings.AndMore2, notes.Count - shown)) : notes;
        _toastService.ShowWarning(StaleAnswersToastTitle, string.Join(Environment.NewLine, lines));
    }

    internal void ClearXfaNotice()
    {
        _xfaCertificationRemovedOnSave = false;
        _isXfaFormFillable = false;
        _whyNotCompletable = null;
        IsXfaFormLaidOut = false;
        HasXfaLayoutWarnings = false;
        XfaFormKind = PdfXfaFormKind.None;
        IsXfaNoticeOpen = false;
    }
}
