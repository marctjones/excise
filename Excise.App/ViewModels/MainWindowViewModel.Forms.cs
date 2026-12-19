using Excise.Core.Document;
using Excise.Core.Primitives;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using Excise.Core.Encryption;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel : IFormFieldHost
{
    // ── AcroForm fields: FormFieldActions (#2150). These members forward to it under their
    //    original names, so XAML bindings and tests are unchanged. ─────────────────────────

    /// <summary>Form fields: overlay, fill gate, authoring, auto-detect, flattened copy.</summary>
    internal FormFieldActions FormFields { get; }

    /// <inheritdoc cref="FormFieldActions.FormAuthoringFieldType"/>
    public PdfFieldType FormAuthoringFieldType
    {
        get => FormFields.FormAuthoringFieldType;
        set => FormFields.FormAuthoringFieldType = value;
    }

    /// <summary>
    /// The toolbar's field-type combo chose <paramref name="label"/>: the field type the next
    /// drag in authoring mode creates. An unknown or missing label is a text field.
    /// </summary>
    internal void SelectFormAuthoringFieldType(string? label) =>
        FormAuthoringFieldType = (label ?? "Text") switch
        {
            "Checkbox" => PdfFieldType.Button,
            "Choice"   => PdfFieldType.Choice,
            "Signature"=> PdfFieldType.Signature,
            _          => PdfFieldType.Text,
        };

    /// <inheritdoc cref="FormFieldActions.CurrentPageFormFields"/>
    public IReadOnlyList<PdfField> CurrentPageFormFields => FormFields.CurrentPageFormFields;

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

    /// <inheritdoc cref="FormFieldActions.AutoDetectAndApplyFormFields"/>
    public int AutoDetectAndApplyFormFields() => FormFields.AutoDetectAndApplyFormFields();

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

    string IFormFieldHost.CurrentFilePath => _currentFilePath;

    bool IFormFieldHost.EnsureDocumentPermission(DocumentAction action, string actionDescription) =>
        EnsureDocumentPermission(action, actionDescription);

    void IFormFieldHost.RaiseDirtyStateChanged()
    {
        this.RaisePropertyChanged(nameof(SaveButtonText));
        this.RaisePropertyChanged(nameof(StatusBarText));
    }

    Task IFormFieldHost.RefreshKeepingReadingPositionAsync()
    {
        RequestPreserveReadingPosition();
        return RefreshAfterDocumentMutationAsync();
    }

    async Task IFormFieldHost.RefreshAfterContentChangeAsync()
    {
        RequestPreserveReadingPosition();
        await RefreshAfterDocumentMutationAsync();
        RequestViewerRenderRefresh();
    }

    void IFormFieldHost.ApplyPendingTypewriterText(PdfDocument copy) => ApplyPendingTypewriterText(copy);

    Task IFormFieldHost.ReopenSavedCopyAsync(string filePath)
    {
        ClearPendingTypewriterText();
        FileState.MarkSaved();
        return LoadDocumentAsync(filePath);
    }

    void IFormFieldHost.ReportCertificationRemovals(IReadOnlyList<string>? removals) =>
        ReportCertificationRemovals(removals);

    /// <summary>Re-raises the form fields' property changes under the same names.</summary>
    private void OnFormFieldsPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => this.RaisePropertyChanged(e.PropertyName);
}
