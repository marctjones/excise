using System.Linq;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// The banner shown when the parser had to repair a document to open it (#2276):
/// the document's <see cref="Excise.Core.Document.PdfDocument.LoadWarnings"/>. What
/// is on screen is excise's reconstruction, and content the damage cut off is not in
/// it; another reader may show the file differently. Persistent and closable, like
/// the attachments and XFA notices beside it, because that stays true while the
/// document is open.
/// </summary>
internal partial class MainWindowViewModel
{
    internal const string RepairNoticeTitleText = "Document was repaired to open";

    /// <summary>Title of the repair banner, for the view to bind to.</summary>
    public string RepairNoticeTitle => RepairNoticeTitleText;

    private bool _isRepairNoticeOpen;

    /// <summary>Whether the repair banner is showing; its close button writes false back.</summary>
    public bool IsRepairNoticeOpen
    {
        get => _isRepairNoticeOpen;
        set => this.RaiseAndSetIfChanged(ref _isRepairNoticeOpen, value);
    }

    private string _repairNoticeMessage = string.Empty;

    /// <summary>What the parser repaired, and what that means for a redaction.</summary>
    public string RepairNoticeMessage
    {
        get => _repairNoticeMessage;
        private set => this.RaiseAndSetIfChanged(ref _repairNoticeMessage, value);
    }

    /// <summary>Show the banner when the document just opened carries load warnings.</summary>
    internal void ShowRepairNoticeOnOpen()
    {
        var warnings = PdfCoreDocument?.LoadWarnings;
        if (warnings is not { Count: > 0 })
        {
            ClearRepairNotice();
            return;
        }

        RepairNoticeMessage = string.Join(" ", warnings.Distinct()) +
            " Other readers may show this file differently, and a redaction covers only what the repair recovered.";
        IsRepairNoticeOpen = true;
    }

    /// <summary>Hide the banner; the document it described is gone or replaced.</summary>
    internal void ClearRepairNotice()
    {
        IsRepairNoticeOpen = false;
        RepairNoticeMessage = string.Empty;
    }
}
