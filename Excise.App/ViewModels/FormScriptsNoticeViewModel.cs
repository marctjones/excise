using Excise.App.Models;
using Excise.Forms.Calculation;
using Microsoft.Extensions.Logging;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The banner for a form with field scripts excise does not run (#2369). Acrobat's standard formats,
/// ranges and totals are carried out without running any script; a form that computes a total with
/// anything else would show a stale number with nothing to say so. XAML binds to it directly.
/// </summary>
internal sealed class FormScriptsNoticeViewModel : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly OpenDocument _document;
    private readonly FormFieldActions _formFields;
    private bool _isOpen;
    private string _message = string.Empty;
    private NoticeSeverity _severity;

    public FormScriptsNoticeViewModel(ILogger logger, OpenDocument document, FormFieldActions formFields)
    {
        _logger = logger;
        _document = document;
        _formFields = formFields;
    }

    public string Title => Strings.ThisFormUsesScriptsExciseDoesnt;

    /// <summary>Whether the banner is showing; its close button writes false back.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => this.RaiseAndSetIfChanged(ref _isOpen, value);
    }

    /// <summary>Which fields will not update by themselves, or that custom formats are not applied.</summary>
    public string Message
    {
        get => _message;
        private set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    /// <summary>A warning when a total will be stale; information when only formats are custom.</summary>
    public NoticeSeverity Severity
    {
        get => _severity;
        private set => this.RaiseAndSetIfChanged(ref _severity, value);
    }

    /// <summary>Show the banner when the document just opened has scripts excise does not run.</summary>
    internal void ShowOnOpen()
    {
        Clear();
        if (_document.Pdf is not { } document || !_formFields.HasFormFields)
            return;
        try
        {
            var (calculated, others) = FormFieldScripts.FindNotRun(document);
            if (FormFieldScripts.DescribeNotRun(calculated, others) is not { } message)
                return;
            Severity = calculated.Count > 0 ? NoticeSeverity.Warning : NoticeSeverity.Informational;
            Message = message;
            IsOpen = true;
        }
        catch (System.Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "Reading the form's scripts failed");
        }
    }

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void Clear()
    {
        IsOpen = false;
        Message = string.Empty;
    }
}
