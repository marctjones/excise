using Excise.App.Models;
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
    internal void ShowFormScriptsNoticeOnOpen() => FormScriptsNotice.ShowOnOpen();

    internal void SetFormScriptsNotice(NoticeSeverity severity, string message)
    {
        FormScriptsNoticeSeverity = severity;
        FormScriptsNoticeMessage = message;
        IsFormScriptsNoticeOpen = true;
    }

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void ClearFormScriptsNotice()
    {
        IsFormScriptsNoticeOpen = false;
        FormScriptsNoticeMessage = string.Empty;
    }
}
