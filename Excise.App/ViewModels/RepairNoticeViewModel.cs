using System.Linq;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The banner shown when the parser had to repair a document to open it (#2276):
/// the document's <see cref="Excise.Core.Document.PdfDocument.LoadWarnings"/>. What
/// is on screen is excise's reconstruction, and content the damage cut off is not in
/// it; another reader may show the file differently. Persistent and closable, like
/// the attachments and XFA notices beside it, because that stays true while the
/// document is open. XAML binds to it directly.
/// </summary>
internal sealed class RepairNoticeViewModel : ViewModelBase
{
    private readonly OpenDocument _document;
    private bool _isOpen;
    private string _message = string.Empty;

    public RepairNoticeViewModel(OpenDocument document)
    {
        _document = document;
    }

    public string Title => "Document was repaired to open";

    /// <summary>Whether the banner is showing; its close button writes false back.</summary>
    public bool IsOpen
    {
        get => _isOpen;
        set => this.RaiseAndSetIfChanged(ref _isOpen, value);
    }

    /// <summary>What the parser repaired, and what that means for a redaction.</summary>
    public string Message
    {
        get => _message;
        private set => this.RaiseAndSetIfChanged(ref _message, value);
    }

    /// <summary>Show the banner when the document just opened carries load warnings.</summary>
    internal void ShowOnOpen()
    {
        var warnings = _document.Pdf?.LoadWarnings;
        if (warnings is not { Count: > 0 })
        {
            Clear();
            return;
        }

        Message = string.Join(" ", warnings.Distinct()) +
            " Other readers may show this file differently, and a redaction covers only what the repair recovered.";
        IsOpen = true;
    }

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void Clear()
    {
        IsOpen = false;
        Message = string.Empty;
    }
}
