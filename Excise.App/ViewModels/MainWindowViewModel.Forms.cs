using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IFormFieldHost
{
    /// <summary>Form fields: overlay, fill gate, authoring, auto-detect, flattened copy.</summary>
    public FormFieldActions FormFields { get; private set; }

    /// <summary>
    /// Save Flattened Copy has something to fix in place: a form (#2448) or a signature picture
    /// (#2589), the one just put down included.
    /// </summary>
    public bool CanSaveFlattenedCopy =>
        FormFields.HasFormFields || AnnotationInventory.HasSignaturePictures || Placing.Placement is { IsPlaced: true, Request.IsSignature: true };

    string IFormFieldHost.CurrentFilePath => SuggestionPath;

    Task IFormFieldHost.DocumentReadyAsync() => Document.Ready;

    void IFormFieldHost.JumpToPage(int pageIndex) => Navigation.JumpTo(pageIndex);

    bool IFormFieldHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        Permissions.EnsureDocumentPermission(action, actionDescription);

    string? IFormFieldHost.RefusalToFill(PdfField field) => CertificateSigning.RefusalToFill(field);

    void IFormFieldHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    Task IFormFieldHost.RefreshKeepingReadingPositionAsync()
    {
        RequestPreserveReadingPosition();
        return DocumentReload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.FieldValues);
    }

    async Task IFormFieldHost.RefreshAfterContentChangeAsync()
    {
        RequestPreserveReadingPosition();
        await DocumentReload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.FieldValues | DocumentChangeKinds.PageContent);
        RequestViewerRenderRefresh();
    }

    async Task IFormFieldHost.RedrawPagesAsync()
    {
        RequestPreserveReadingPosition();
        await DocumentReload.RefreshAfterDocumentMutationAsync(DocumentChangeKinds.None);
        RequestViewerRenderRefresh();
    }

    void IFormFieldHost.ReportFieldsChanged(IReadOnlyCollection<int>? pages) =>
        Document.ReportChange(DocumentChangeKinds.FieldValues, pages);

    void IFormFieldHost.RefreshXfaWarnings() => XfaNotice.RefreshWarnings();

    void IFormFieldHost.ReportCertificationRemovals(IReadOnlyList<string>? removals) =>
        XfaNotice.ReportCertificationRemovals(removals);

    private void OnFormFieldsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FormFieldActions.HasXfaRowSections))
            RaiseFormAvailability();
    }

    private void RaiseFormAvailability()
    {
        FormFields.RaiseHasFormFields();
        this.RaisePropertyChanged(nameof(CanSaveFlattenedCopy));
    }
}
