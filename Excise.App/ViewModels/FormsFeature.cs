using Excise.App.Models;
using Excise.Core.Document;
using Excise.Objects.Encryption;
using PdfCoreDocument = Excise.Core.Document.PdfDocument;

namespace Excise.App.ViewModels;

/// <summary>Form fields, XFA forms included, and the two banners on what a form cannot do here.</summary>
internal sealed class FormsFeature : IFormFieldHost
{
    private readonly FeatureContext _context;
    private readonly PageViewFeature _view;
    private readonly DocumentReloadActions _reload;

    internal FormsFeature(FeatureContext context, PageViewFeature view, UnwrittenWork unwritten, DocumentReloadActions reload)
    {
        _context = context;
        _view = view;
        _reload = reload;
        XfaNotice = new XfaNoticeViewModel(
            context.Logger, context.DocumentService, context.Toasts, context.Document, context.Lifecycle);
        Fields = new FormFieldActions(
            context.Logger, context.DocumentService, context.FilePicker, context.Toasts, context.FileState,
            context.History.Store, unwritten.Copies, this, context.Lifecycle);
        Fields.XfaRuns.Ask = question => context.Messages.AskForFormAsync(
            FormFieldActions.FormQuestionTitle, Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(question.Text), question.Buttons);
        context.History.BeforeReplay = Fields.XfaRuns.SettledAsync;
        context.Permissions.IsFormBusy = () => Fields.XfaRuns.IsBusy;
        ScriptsNotice = new FormScriptsNoticeViewModel(context.Logger, context.Document, Fields); // #2369
        context.Lifecycle.Closing += (_, _) => ScriptsNotice.Clear();
        context.Lifecycle.OpenFailed += (_, _) =>
        {
            ClearXfaNotice();
            ScriptsNotice.Clear();
        };
    }

    internal FormFieldActions Fields { get; }

    internal XfaNoticeViewModel XfaNotice { get; }

    internal FormScriptsNoticeViewModel ScriptsNotice { get; }

    /// <summary>Why a signature keeps a field from being filled (#2593). <see cref="SigningFeature"/> answers it.</summary>
    internal Func<PdfField, string?> RefusalToFill { get; set; } = _ => null;

    /// <summary>
    /// There is something Save Flattened Copy would fix in place: form fields, or a signature picture
    /// (#2589), also one still being placed.
    /// </summary>
    public bool CanSaveFlattenedCopy =>
        Fields.HasFormFields || _context.Annotations.HasSignaturePictures
        || _view.Placing.Placement is { IsPlaced: true, Request.IsSignature: true };

    internal void RefreshXfaNotice()
    {
        XfaNotice.RefreshXfaNotice();
        Fields.RefreshXfaRowSections(); // #2032
    }

    internal void ClearXfaNotice()
    {
        XfaNotice.ClearXfaNotice();
        // #2032: not a refresh; on open the previous document is still current here.
        Fields.ClearXfaRowSections();
    }

    string IOperationStatus.OperationStatus
    {
        get => _context.Status.OperationStatus;
        set => _context.Status.OperationStatus = value;
    }

    Task IFormFieldHost.DocumentReadyAsync() => _context.Document.Ready;

    PdfCoreDocument? IFormFieldHost.PdfCoreDocument => _context.Document.Pdf;

    int IFormFieldHost.CurrentPageIndex => _view.Navigation.CurrentPageIndex;

    void IFormFieldHost.JumpToPage(int pageIndex) => _view.Navigation.JumpTo(pageIndex);

    string IFormFieldHost.CurrentFilePath => _context.Document.SuggestionPath;

    bool IFormFieldHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        _context.Permissions.EnsureDocumentPermission(action, actionDescription);

    string? IFormFieldHost.RefusalToFill(PdfField field) => RefusalToFill(field);

    void IFormFieldHost.RaiseDirtyStateChanged() => _context.Document.RaiseEditsChanged();

    void IFormFieldHost.ReportFieldsChanged(IReadOnlyCollection<int>? pages) =>
        _context.Document.ReportChange(DocumentChangeKinds.FieldValues, pages);

    async Task IFormFieldHost.RedrawPagesAsync()
    {
        await ReloadAsync(DocumentChangeKinds.None);
        _context.Document.RequestRender();
    }

    Task IFormFieldHost.RefreshKeepingReadingPositionAsync() => ReloadAsync(DocumentChangeKinds.FieldValues);

    async Task IFormFieldHost.RefreshAfterContentChangeAsync()
    {
        await ReloadAsync(DocumentChangeKinds.FieldValues | DocumentChangeKinds.PageContent);
        _context.Document.RequestRender();
    }

    private Task ReloadAsync(DocumentChangeKinds kinds)
    {
        _view.Viewer.PreserveReadingPosition();
        return _reload.RefreshAfterDocumentMutationAsync(kinds);
    }

    void IFormFieldHost.RefreshXfaWarnings() => XfaNotice.RefreshWarnings();

    Task IFormFieldHost.OpenSavedFileAsync(string path) => _context.Files.OpenSavedFileAsync(path);

    void IFormFieldHost.ReportCertificationRemovals(IReadOnlyList<string>? removals) =>
        XfaNotice.ReportCertificationRemovals(removals);
}
