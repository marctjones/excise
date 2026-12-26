using Excise.App.Models;
using Excise.Core.Forms;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The banner for a form with field scripts excise does not run (#2369). Acrobat's standard formats,
/// ranges and totals are carried out without running any script; a form that computes a total with
/// anything else would show a stale number with nothing to say so.
/// </summary>
internal partial class MainWindowViewModel
{
    internal const string FormScriptsNoticeTitleText = "This form uses scripts excise doesn't run.";

    /// <summary>Title of the form scripts banner, for the view to bind to.</summary>
    public string FormScriptsNoticeTitle => FormScriptsNoticeTitleText;

    private bool _isFormScriptsNoticeOpen;

    /// <summary>Whether the form scripts banner is showing; its close button writes false back.</summary>
    public bool IsFormScriptsNoticeOpen
    {
        get => _isFormScriptsNoticeOpen;
        set => this.RaiseAndSetIfChanged(ref _isFormScriptsNoticeOpen, value);
    }

    private string _formScriptsNoticeMessage = string.Empty;

    /// <summary>Which fields will not update by themselves, or that custom formats are not applied.</summary>
    public string FormScriptsNoticeMessage
    {
        get => _formScriptsNoticeMessage;
        private set => this.RaiseAndSetIfChanged(ref _formScriptsNoticeMessage, value);
    }

    private NoticeSeverity _formScriptsNoticeSeverity;

    /// <summary>A warning when a total will be stale; information when only formats are custom.</summary>
    public NoticeSeverity FormScriptsNoticeSeverity
    {
        get => _formScriptsNoticeSeverity;
        private set => this.RaiseAndSetIfChanged(ref _formScriptsNoticeSeverity, value);
    }

    /// <summary>Show the banner when the document just opened has scripts excise does not run.</summary>
    internal void ShowFormScriptsNoticeOnOpen()
    {
        ClearFormScriptsNotice();
        // HasFormFields has already looked for a form; most documents have none and stop here.
        if (PdfCoreDocument is not { } document || !HasFormFields)
            return;
        try
        {
            var (calculated, others) = FormFieldScripts.FindNotRun(document);
            if (FormFieldScripts.DescribeNotRun(calculated, others) is not { } message)
                return;
            FormScriptsNoticeSeverity = calculated.Count > 0 ? NoticeSeverity.Warning : NoticeSeverity.Informational;
            FormScriptsNoticeMessage = message;
            IsFormScriptsNoticeOpen = true;
        }
        catch (System.Exception ex) when (Excise.Core.ExceptionPolicy.IsRecoverable(ex))
        {
            // A notice must never stop a document opening.
            _logger.LogWarning(ex, "Reading the form's scripts failed");
        }
    }

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void ClearFormScriptsNotice()
    {
        IsFormScriptsNoticeOpen = false;
        FormScriptsNoticeMessage = string.Empty;
    }
}
