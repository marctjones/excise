using System.Collections.Generic;
using System.ComponentModel;
using System.Reactive;
using Excise.App.Services.Printing;
using Excise.Authoring.Editing;
using Excise.Redaction;
using ReactiveUI;

namespace Excise.App.ViewModels;

/// <summary>
/// File ▸ Print… lives in <see cref="PrintActions"/> (#2381, #2814). These members forward to it
/// under their original names, so bindings, the macOS menu, Preferences and tests are unchanged.
/// </summary>
internal partial class MainWindowViewModel : IPrintHost
{
    internal static string PrintNeedsDocumentMessage => PrintActions.PrintNeedsDocumentMessage;

    /// <summary>Print…, its scaling preference, commands and whether it is enabled.</summary>
    public PrintActions Printing { get; private set; }

    /// <inheritdoc cref="PrintActions.PrintCommand"/>
    public ReactiveCommand<Unit, Unit> PrintCommand => Printing.PrintCommand;

    /// <inheritdoc cref="PrintActions.PrintToPdfCommand"/>
    public ReactiveCommand<Unit, Unit> PrintToPdfCommand => Printing.PrintToPdfCommand;

    /// <inheritdoc cref="PrintActions.PrintScaling"/>
    public PrintScalingMode PrintScaling
    {
        get => Printing.PrintScaling;
        set => Printing.PrintScaling = value;
    }

    /// <inheritdoc cref="PrintActions.PrintAsImage"/>
    public bool PrintAsImage
    {
        get => Printing.PrintAsImage;
        set => Printing.PrintAsImage = value;
    }

    /// <inheritdoc cref="PrintActions.ApplyPrintScalingPreference"/>
    public void ApplyPrintScalingPreference(string? printScaling) => Printing.ApplyPrintScalingPreference(printScaling);

    /// <inheritdoc cref="PrintActions.CanPrint"/>
    public bool CanPrint => Printing.CanPrint;

    /// <inheritdoc cref="PrintActions.PrintDisabledReason"/>
    public string? PrintDisabledReason => Printing.PrintDisabledReason;

    /// <inheritdoc cref="PrintActions.PrintToolTip"/>
    public string PrintToolTip => Printing.PrintToolTip;

    /// <inheritdoc cref="PrintActions.PrintToPdfToolTip"/>
    public string PrintToPdfToolTip => Printing.PrintToPdfToolTip;

    /// <inheritdoc cref="PrintActions.CancelPrintInProgress"/>
    internal void CancelPrintInProgress() => Printing.CancelPrintInProgress();

    string IPrintHost.CurrentFilePath => CurrentFilePath;

    IEnumerable<PdfTypewriterTextOperation> IPrintHost.TypewriterTextOperations => TypewriterTextOperations;

    RedactionOptions IPrintHost.PrintRedactionOptions => RedactionPreferences.ToOptions();

    Task IPrintHost.FinishTypingOnPage() => FinishTypingOnPage();

    void IPrintHost.SyncPendingRedactionPages() => SyncPendingRedactionPages();

    private void RaiseContentPermissionsWithDocumentState(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsDocumentLoaded) or nameof(PdfCoreDocument))
            RaiseContentPermissionsChanged();   // #1816: the context menu's Copy/annotate items follow /P too
    }

    /// <summary>Re-raises Print…'s property changes under the same names.</summary>
    private void OnPrintingPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);
}
