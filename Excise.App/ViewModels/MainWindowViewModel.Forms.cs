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
    // ── AcroForm fields: FormFieldActions (#2150). These members forward to it under their
    //    original names, so XAML bindings and tests are unchanged. ─────────────────────────

    /// <summary>Form fields: overlay, fill gate, authoring, auto-detect, flattened copy.</summary>
    public FormFieldActions FormFields { get; private set; }

    /// <inheritdoc cref="FormFieldActions.FormAuthoringFieldType"/>
    public PdfFieldType FormAuthoringFieldType
    {
        get => FormFields.FormAuthoringFieldType;
        set => FormFields.FormAuthoringFieldType = value;
    }

    /// <summary>The field types the form-authoring toolbar offers, in its order.</summary>
    public IReadOnlyList<PdfFieldType> AuthorableFieldTypes => FormFieldActions.AuthorableFieldTypes;

    /// <inheritdoc cref="FormFieldActions.CurrentPageFormFields"/>
    public IReadOnlyList<PdfField> CurrentPageFormFields => FormFields.CurrentPageFormFields;

    /// <inheritdoc cref="FormFieldActions.HasFormFields"/>
    public bool HasFormFields => FormFields.HasFormFields;

    /// <summary>
    /// Save Flattened Copy has something to fix in place: a form (#2448) or a signature picture
    /// (#2589), the one just put down included.
    /// </summary>
    public bool CanSaveFlattenedCopy =>
        HasFormFields || AnnotationInventory.HasSignaturePictures || Placing.Placement is { IsPlaced: true, Request.IsSignature: true };

    /// <inheritdoc cref="FormFieldActions.FormFieldsForPage"/>
    public Func<int, IReadOnlyList<PdfField>> FormFieldsForPage => FormFields.FormFieldsForPage;

    /// <inheritdoc cref="FormFieldActions.FormFieldEditGate"/>
    public Func<bool> FormFieldEditGate => FormFields.FormFieldEditGate;

    /// <inheritdoc cref="FormFieldActions.OverlayFields"/>
    internal static IReadOnlyList<PdfField> OverlayFields(PdfPage page) => FormFieldActions.OverlayFields(page);

    /// <inheritdoc cref="FormFieldActions.OnFormFieldEdited"/>
    public void OnFormFieldEdited(PdfField field, string? newValue, string? oldValue) =>
        FormFields.OnFormFieldEdited(field, newValue, oldValue);

    /// <inheritdoc cref="FormFieldActions.OnFormFieldRectDrawn"/>
    public void OnFormFieldRectDrawn(PdfRectangle rect, int pageNumber) =>
        FormFields.OnFormFieldRectDrawn(rect, pageNumber);

    /// <inheritdoc cref="FormFieldActions.AutoDetectAndApplyFormFieldsAsync"/>
    public Task<int> AutoDetectAndApplyFormFieldsAsync() => FormFields.AutoDetectAndApplyFormFieldsAsync();

    /// <inheritdoc cref="FormFieldActions.OnFormFieldEditRejected"/>
    public void OnFormFieldEditRejected(string fieldName, string message) =>
        FormFields.OnFormFieldEditRejected(fieldName, message);

    private Task SaveFlattenedFormCopyAsync() => FormFields.SaveFlattenedFormCopyAsync();

    /// <inheritdoc cref="FormFieldActions.SaveFlattenedFormCopyAsAsync"/>
    public Task SaveFlattenedFormCopyAsAsync(string filePath) => FormFields.SaveFlattenedFormCopyAsAsync(filePath);

    /// <inheritdoc cref="FormFieldActions.SuggestFlattenedFormFilename"/>
    internal static string SuggestFlattenedFormFilename(string currentFilePath) =>
        FormFieldActions.SuggestFlattenedFormFilename(currentFilePath);

    /// <inheritdoc cref="FormFieldActions.SuggestedStartDirectoryOf"/>
    internal static string? SuggestedStartDirectoryOf(string currentFilePath) =>
        FormFieldActions.SuggestedStartDirectoryOf(currentFilePath);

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
        ReportCertificationRemovals(removals);

    /// <summary>Re-raises the form fields' property changes under the same names.</summary>
    private void OnFormFieldsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);
}
