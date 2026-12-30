using Excise.Annotations;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Encryption;
using Excise.Objects.Primitives;
using Excise.Redaction;
using Excise.Xfa;
using Microsoft.Extensions.Logging;
using Excise.App.Services;
using Excise.App.Services.Host;
using ReactiveUI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive;
using Excise.Avalonia.Controls;
using System.Threading.Tasks;

namespace Excise.App.ViewModels;

/// <summary>
/// AcroForm fields in the GUI: the fields the viewer overlays for editing, the /P gate on
/// filling them, authoring and auto-detecting fields, undo and redo of each, and Save Flattened
/// Form Copy.
/// </summary>
/// <remarks>
/// Split out of <c>MainWindowViewModel</c> (#2150): the window's view-model keeps forwarding
/// members with the same names, so XAML bindings, the macOS menu and tests are unchanged. This
/// class reaches the window only through <see cref="IFormFieldHost"/>. Arming the authoring
/// tool (<c>IsFormAuthoringMode</c>) stays with the other tools on the window's view-model.
/// </remarks>
internal sealed class FormFieldActions : ViewModelBase
{
    private readonly ILogger _logger;
    private readonly PdfDocumentService _documentService;
    private readonly IFilePicker _filePicker;
    private readonly ToastService _toastService;
    private readonly DocumentStateManager _fileState;
    private readonly EditHistoryService _history;
    private readonly OutgoingCopyActions _outgoing;
    private readonly IFormFieldHost _host;

    public FormFieldActions(
        ILogger logger,
        PdfDocumentService documentService,
        IFilePicker filePicker,
        ToastService toastService,
        DocumentStateManager fileState,
        EditHistoryService history,
        OutgoingCopyActions outgoing,
        IFormFieldHost host,
        DocumentLifecycle? lifecycle = null)
    {
        _logger = logger;
        _documentService = documentService;
        _filePicker = filePicker;
        _toastService = toastService;
        _fileState = fileState;
        _history = history;
        _outgoing = outgoing;
        _host = host;
        if (lifecycle != null)
            lifecycle.Closing += (_, _) =>
            {
                XfaRuns.Close();
                ClearXfaRowSections(); // #2032
            };

        EditedCommand = ViewerEventCommand.Create<FormFieldEditedEventArgs>(
            e => OnFormFieldEdited(e.Field, e.NewValue, e.OldValue));
        EditRejectedCommand = ViewerEventCommand.Create<FormFieldEditRejectedEventArgs>(
            e => OnFormFieldEditRejected(e.FieldName, e.Message));
        RectDrawnCommand = ViewerEventCommand.Create<FormFieldRectDrawnEventArgs>(
            e => OnFormFieldRectDrawn(e.Rect, e.PageNumber));
        AutoDetectFieldsCommand = ReactiveCommand.CreateFromTask(AutoDetectAndApplyFormFieldsAsync);
        SaveFlattenedFormCopyCommand = ReactiveCommand.CreateFromTask(SaveFlattenedFormCopyAsync);
        AddXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRowSection>(section => AddXfaRowAsync(section));
        RemoveXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRow>(row => RemoveXfaRowAsync(row));
        ShowXfaRowCommand = ReactiveCommand.Create<Excise.App.Models.XfaRow>(row => ShowXfaRow(row));
        ToggleFormsToolbarCommand = ReactiveCommand.Create(ToggleFormsToolbar);
    }

    public ReactiveCommand<Unit, int> AutoDetectFieldsCommand { get; }

    public ReactiveCommand<Unit, Unit> SaveFlattenedFormCopyCommand { get; }

    /// <summary>#2032: add a row to a repeating section of the dynamic XFA form (the Form rows panel).</summary>
    public ReactiveCommand<Excise.App.Models.XfaRowSection, Unit> AddXfaRowCommand { get; }

    /// <summary>#2032: remove one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> RemoveXfaRowCommand { get; }

    /// <summary>#2553: go to one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> ShowXfaRowCommand { get; }

    /// <summary>#2410 — View ▸ Toolbars ▸ Forms (Form Authoring and Auto-detect Fields).</summary>
    public ReactiveCommand<Unit, Unit> ToggleFormsToolbarCommand { get; }

    /// <summary>Changes to a dynamic XFA form that are being worked out (#2754).</summary>
    public XfaFormRuns XfaRuns { get; } = new();

    // The viewer's form-field events, bound in MainWindow.axaml (#2431).
    public ReactiveCommand<FormFieldEditedEventArgs, Unit> EditedCommand { get; }
    public ReactiveCommand<FormFieldEditRejectedEventArgs, Unit> EditRejectedCommand { get; }
    public ReactiveCommand<FormFieldRectDrawnEventArgs, Unit> RectDrawnCommand { get; }

    private PdfFieldType _formAuthoringFieldType = PdfFieldType.Text;

    /// <summary>The field types a drag can create, in the order the toolbar lists them.</summary>
    public static IReadOnlyList<PdfFieldType> AuthorableFieldTypes { get; } =
        [PdfFieldType.Text, PdfFieldType.Button, PdfFieldType.Choice, PdfFieldType.Signature];

    /// <summary>
    /// Field type the next drag-rect should produce when authoring.
    /// </summary>
    public PdfFieldType FormAuthoringFieldType
    {
        get => _formAuthoringFieldType;
        set => this.RaiseAndSetIfChanged(ref _formAuthoringFieldType, value);
    }

    /// <summary>
    /// AcroForm fields whose widget annotations are on the currently
    /// displayed page. Bound to PdfViewerControl.FormFields so the user can
    /// edit values inline. Empty when the document has no AcroForm.
    /// </summary>
    public IReadOnlyList<PdfField> CurrentPageFormFields
    {
        get
        {
            if (_host.PdfCoreDocument == null || _host.CurrentPageIndex < 0 || _host.CurrentPageIndex >= _documentService.PageCount)
                return Array.Empty<PdfField>();
            try
            {
                return OverlayFields(_host.PdfCoreDocument.GetPage(_host.CurrentPageIndex + 1));
            }
            catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
            {
                return Array.Empty<PdfField>();
            }
        }
    }

    // Weak (#2512): a strong reference kept the closed document alive until the next read.
    private WeakReference<PdfDocument>? _formPresenceDocument;
    private bool _hasFormFields;

    /// <summary>
    /// The open document has a form to flatten (#2448): AcroForm fields, or XFA rows. Read once
    /// per loaded document; every edit that adds a field reloads the document.
    /// </summary>
    public bool HasFormFields
    {
        get
        {
            var document = _host.PdfCoreDocument;
            if (document == null)
                return false;
            if (_formPresenceDocument == null
                || !_formPresenceDocument.TryGetTarget(out var known)
                || !ReferenceEquals(document, known))
            {
                _formPresenceDocument = new WeakReference<PdfDocument>(document);
                try
                {
                    _hasFormFields = document.GetAcroForm()?.Fields.Count > 0;
                }
                catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
                {
                    _hasFormFields = false;
                }
            }
            return _hasFormFields || HasXfaRowSections;
        }
    }

    /// <summary>
    /// AcroForm fields of any page by 1-based number. Bound to
    /// PdfViewerControl.PageFormFieldsProvider so the continuous view (the
    /// default) can offer every visible page's fields, not just the current
    /// one (#1807). A stable delegate: rebinding it would rebuild every slot.
    /// </summary>
    public Func<int, IReadOnlyList<PdfField>> FormFieldsForPage =>
        _formFieldsForPage ??= GetFormFieldsForPage;

    private Func<int, IReadOnlyList<PdfField>>? _formFieldsForPage;

    /// <summary>
    /// Bound to PdfViewerControl.FormFieldEditGate, which asks it BEFORE a field
    /// stores an edit (#1874): /P bit 6 or 9 gates filling interactive form fields
    /// (#642). Asked after the store, a refusal left the value in the field for the
    /// next save to write.
    /// </summary>
    public Func<bool> FormFieldEditGate =>
        _formFieldEditGate ??= () => _host.EnsureDocumentPermission(DocumentAction.FillForms, Strings.FillingFormFields);

    private Func<bool>? _formFieldEditGate;

    private IReadOnlyList<PdfField> GetFormFieldsForPage(int pageNumber)
    {
        if (_host.PdfCoreDocument == null || pageNumber < 1 || pageNumber > _documentService.PageCount)
            return Array.Empty<PdfField>();
        try
        {
            return OverlayFields(_host.PdfCoreDocument.GetPage(pageNumber));
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return Array.Empty<PdfField>();
        }
    }

    /// <summary>
    /// The page's fields the form overlay offers for editing. A field excise generated for a dynamic
    /// XFA form (#2028) is offered when this session laid the form out and the field is shown
    /// (#2030, S3; <c>XfaDynamicFill.OffersInput</c>): setting it writes the datasets and lays the
    /// form out again (#2029). A form excise saved is made fillable again when it is reopened (#2031);
    /// one that could not be (pages added since) keeps its generated fields out: its pages show the
    /// values, and an input could only refuse. A field the form hides gets no input either (#2539).
    /// </summary>
    internal static IReadOnlyList<PdfField> OverlayFields(PdfPage page)
    {
        var fields = page.GetFormFields().Where(f => !f.IsHidden).ToList();
        var generated = Excise.Xfa.PdfXfaLayout.GeneratedXfaWidgets(page);
        if (generated.Count == 0)
            return fields;
        return fields
            .Where(f => !f.WidgetDictionaries.Any(generated.Contains)
                || Excise.Xfa.XfaDynamicFill.OffersInput(page.Document, f))
            .ToList();
    }

    private readonly Dictionary<string, string?> _xfaValuesOnTheWay = new(StringComparer.Ordinal);

    /// <summary>
    /// Bound to PdfViewerControl.FormFieldStore: a value for a field of a dynamic XFA form, whose scripts and layout
    /// can take a while, is worked out beside the document (#2754). A push button of such a form is pressed, and has no
    /// value (#2878). Null for any other field.
    /// </summary>
    internal Task? StoreXfaValue(PdfField field, string? value)
    {
        if (_host.PdfCoreDocument is not { XfaFillSession: { } session } document || !IsDynamicXfaField(field))
            return null;
        var name = field.FullName;
        if (field.IsPushButton)
        {
            if (!FormFieldEditGate())
                return Task.CompletedTask;
            return _host.RefusalToFill(field) is { } locked ? throw new InvalidOperationException(locked) : PressXfaButtonAsync(document, name);
        }
        // The fields on screen may be the ones from before the last change, so ask the form itself.
        var now = document.GetAcroForm()?.FindField(name) ?? field;
        var held = _xfaValuesOnTheWay.TryGetValue(name, out var onTheWay) ? onTheWay : now.Value;
        if (string.Equals(held ?? "", value ?? "", StringComparison.Ordinal)
            || (now.FieldType == PdfFieldType.Choice && value != null && string.Equals(now.OptionShowing(held), value, StringComparison.Ordinal))
            || !FormFieldEditGate())
        {
            return Task.CompletedTask;
        }
        if (_host.RefusalToFill(now) is { } refusal)
            throw new InvalidOperationException(refusal);
        Excise.Xfa.XfaDynamicFill.Check(session, name, value);
        return FillXfaAsync(document, name, value);
    }

    /// <summary>Counted as an edit at once: a window closed meanwhile asks, and its Save waits for the value.</summary>
    private async Task FillXfaAsync(PdfDocument document, string name, string? value)
    {
        string? oldValue = null;
        _xfaValuesOnTheWay[name] = value;
        _fileState.FormFieldEditsCount++;
        NotifyFormDirtyStateChanged();
        try
        {
            await XfaRuns.RunAsync(
                () =>
                {
                    // Read when its turn comes: the scripts of an entry before it may have set this field.
                    oldValue = document.GetAcroForm()?.FindField(name)?.Value;
                    return Excise.Xfa.XfaFormWork.Fill(document, name, value);
                },
                async _ =>
                {
                    RecordXfaFill(document, name, value, oldValue);
                    await ShowXfaChangeAsync(document, name, ValidationWarnings(document, name, value));
                });
        }
        catch (OperationCanceledException)
        {
            // The document was closed, and its count of edits with it.
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount - 1);
            NotifyFormDirtyStateChanged();
            _logger.LogWarning(ex, "A value of the XFA form was not stored");
            OnFormFieldEditRejected(name, ex.Message);
            await _host.RefreshAfterContentChangeAsync(); // the input still shows the value
        }
        finally
        {
            if (_xfaValuesOnTheWay.TryGetValue(name, out var last) && ReferenceEquals(last, value))
                _xfaValuesOnTheWay.Remove(name);
        }
    }

    private readonly HashSet<string> _xfaPressed = new(StringComparer.Ordinal);
    private bool _xfaDrawingOwed;

    /// <summary>
    /// Run a button's script as an entry's scripts run: beside the window, with Stop, and one Undo for all it changed.
    /// A press that changes nothing is no edit. A second press while the first one waits or runs is a double click.
    /// </summary>
    private async Task PressXfaButtonAsync(PdfDocument document, string name)
    {
        if (!_xfaPressed.Add(name))
            return;
        try
        {
            await XfaRuns.RunAsync(
                () => Excise.Xfa.XfaFormWork.Press(document, name),
                async done =>
                {
                    if (document.XfaFillSession?.LastChange == null)
                    {
                        AfterXfaLayout(document, null, [], pressed: true);
                        if (_xfaDrawingOwed)
                            await DrawXfaChangeAsync();
                        return;
                    }
                    _fileState.FormFieldEditsCount++;
                    NotifyFormDirtyStateChanged();
                    _history.Push(
                        UiText.Format(Strings.Press, ShownFieldName(name)),
                        undo: () => RestoreXfaDataAsync(document, done.Before, dirtyDelta: -1),
                        redo: () => RestoreXfaDataAsync(document, done.After, dirtyDelta: +1),
                        isFormAnswer: true);
                    await ShowXfaChangeAsync(document, pressed: true);
                });
        }
        catch (OperationCanceledException)
        {
            // The document was closed.
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            _logger.LogWarning(ex, "A button of the XFA form did not run");
            _toastService.ShowError(ButtonProblemToastTitle, Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(ex.Message));
            await _host.RefreshAfterContentChangeAsync();
        }
        finally
        {
            _xfaPressed.Remove(name);
        }
    }

    /// <summary>The form was changed: say what its scripts have to say, and draw it, unless another change will.</summary>
    private async Task ShowXfaChangeAsync(PdfDocument document, string? filled = null, IReadOnlyList<string>? warnings = null, bool pressed = false)
    {
        // Not inside the input's own LostFocus or KeyDown handler: drawing the form replaces that input and the
        // one a Tab just focused, and the overlay gives the focus back by field name.
        await Task.Yield();
        AfterXfaLayout(document, filled, warnings ?? [], pressed);
        await DrawXfaChangeAsync();
    }

    private async Task DrawXfaChangeAsync()
    {
        _xfaDrawingOwed = XfaRuns.MoreWaiting;
        if (!_xfaDrawingOwed)
            await _host.RefreshAfterContentChangeAsync();
    }

    private void RecordXfaFill(PdfDocument document, string name, string? value, string? oldValue)
    {
        var shownName = Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(name);
        // #2690: the form's own scripts changed more than this field, so the step puts all of the form's data back.
        var scripted = document.XfaFillSession?.LastChange;
        _history.Push(
            UiText.Format(Strings.EditField, shownName),
            undo: () => scripted != null
                ? RestoreXfaDataAsync(document, scripted.Before, dirtyDelta: -1)
                : RefillXfaAsync(name, oldValue, dirtyDelta: -1, held: true),
            redo: () => scripted != null
                ? RestoreXfaDataAsync(document, scripted.After, dirtyDelta: +1)
                : RefillXfaAsync(name, value, dirtyDelta: +1, held: false),
            isFormAnswer: true);
        _logger.LogInformation("Form field '{Field}' set to '{Value}'", shownName, value);
    }

    /// <summary>Undo or redo of a fill no script added to. By name: the document may have been saved since, and read again.</summary>
    private async Task RefillXfaAsync(string name, string? value, int dirtyDelta, bool held)
    {
        if (_host.PdfCoreDocument is not { } document)
            return;
        if (document.GetAcroForm()?.FindField(name) is { } field && !string.Equals(field.Value, value, StringComparison.Ordinal))
            await XfaRuns.RunAsync(() => Excise.Xfa.XfaFormWork.Fill(document, name, value, held), _ => Task.CompletedTask);
        _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount + dirtyDelta);
        NotifyFormDirtyStateChanged();
        await ShowXfaChangeAsync(document);
    }

    /// <summary>
    /// Called by MainWindow when PdfViewerControl raises FormFieldEdited.
    /// <see cref="FormFieldEditGate"/> admitted the edit and the viewer has
    /// already mutated the field value via PdfField.Fill,
    /// so what remains is to mark the document dirty so the Save command
    /// activates and to record the edit for Undo (#1660). The form-fill overlay
    /// reflects the new value already, and the viewer draws the page again with it
    /// (#2537). The field itself identifies the edit, never its
    /// name: a nameless field and two fields sharing one name are told apart
    /// only by their dictionaries (#1865).
    /// </summary>
    /// <param name="oldValue">What the field held before; what Undo puts back.</param>
    public void OnFormFieldEdited(PdfField field, string? newValue, string? oldValue)
    {
        if (_host.PdfCoreDocument is null) return;

        // A field of a dynamic XFA form never gets here: StoreXfaValue takes it (#2754).
        ApplyFormFieldValue(field, newValue, FieldValueSource.Typed);
        // #2285: boxes a static XFA form binds to one value changed with this one; Undo puts them back.
        // #2369: so did the totals the form calculates from it; Redo sets those again, without the check boxes.
        var linked = field.LinkedChanges;
        var totals = linked.Where(c => c.Field.FieldType != PdfFieldType.Button)
            .Select(c => (c.Field, c.Field.Value)).ToList();
        _fileState.FormFieldEditsCount++;
        NotifyFormDirtyStateChanged();
        _host.ReportFieldsChanged(PagesOf(linked.Select(c => c.Field).Prepend(field)));
        var shownName = Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(field.FullName);
        _history.Push(
            UiText.Format(Strings.EditField, shownName),
            undo: () => ApplyFormFieldValueAsync(field, oldValue, dirtyDelta: -1,
                linked.Select(c => (c.Field, c.OldValue)).ToList(), FieldValueSource.Held),
            redo: () => ApplyFormFieldValueAsync(field, newValue, dirtyDelta: +1, totals, FieldValueSource.Typed),
            isFormAnswer: true);
        _logger.LogInformation("Form field '{Field}' set to '{Value}'", shownName, newValue);

        if (field.CalculationProblems.Count > 0)
            _toastService.ShowWarning(Strings.ACalculatedFieldWasNotUpdated,
                string.Join(Environment.NewLine, field.CalculationProblems));

        if (field.FieldType == PdfFieldType.Button)
            CheckBoxRedraw = RedrawAfterCheckBoxEditAsync();
    }

    /// <summary>The numbers of the pages that show <paramref name="fields"/>; null when one does not say.</summary>
    private static HashSet<int>? PagesOf(IEnumerable<PdfField> fields)
    {
        var pages = new HashSet<int>();
        foreach (var field in fields)
        {
            IReadOnlyList<int?> shownOn = field.WidgetPageNumbers.Count > 0 ? field.WidgetPageNumbers : [field.PageNumber];
            foreach (var page in shownOn)
            {
                if ((page ?? field.PageNumber) is not { } number)
                    return null;
                pages.Add(number);
            }
        }
        return pages;
    }

    /// <summary>
    /// Fill a recovered document's field with the text that was still being typed in it (#2664), as
    /// leaving the field would have.
    /// </summary>
    /// <returns>Why the field did not take it, or null.</returns>
    internal async Task<string?> FillWithTypedTextAsync(string fieldName, int? objectNumber, string text)
    {
        if (_host.PdfCoreDocument is not { } document)
            return Strings.NoDocumentIsOpen;
        PdfField? field = null;
        for (var page = 1; page <= document.PageCount && field == null; page++)
        {
            var named = document.GetPage(page).GetFormFields().Where(f => f.FullName == fieldName).ToList();
            field = named.FirstOrDefault(f => f.RawDictionary.ObjectNumber == objectNumber) ?? named.FirstOrDefault();
        }
        if (field == null)
            return Strings.TheFieldIsNotInThe;
        try
        {
            if (StoreXfaValue(field, text) is { } storing)
            {
                await storing;
                return null;
            }
            var before = field.Value;
            field.Fill(text);
            OnFormFieldEdited(field, field.Value, before);
            return null;
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// The page redraw after the latest check box or radio edit (#2286); completed when there is none.
    /// Tests await it.
    /// </summary>
    internal Task CheckBoxRedraw { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// #2286: a check box's input draws no mark of its own; the page draws the form's own appearance
    /// for the state <c>/AS</c> names, so the page is drawn again after a check box changes, together
    /// with any box a static XFA form binds to the same value (#2285). Posted, not run inside the
    /// check box's own event handler: the rebuild replaces that input.
    /// </summary>
    private async Task RedrawAfterCheckBoxEditAsync()
    {
        await Task.Yield();
        await _host.RedrawPagesAsync();
    }

    /// <summary>What follows from the changes to a dynamic XFA form so far, the view rebuilt included. Tests await it.</summary>
    internal Task XfaRefresh => XfaRuns.SettledAsync();

    /// <summary>
    /// #2030: the form's declarative validation tests (nullTest, the datatype, formatTest; XFA 3.3
    /// p381-386) the stored value fails, and its own checks (#2690). Never a refusal: the value is kept and the
    /// document saves (p383 recommends letting the user move on).
    /// </summary>
    private static IReadOnlyList<string> ValidationWarnings(PdfDocument document, string fullName, string? value) =>
        [.. Excise.Xfa.XfaDynamicFill.ValidationWarnings(document, fullName, value).Select(Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay)];

    // ------------------------------------------------------------ XFA rows (#2032)

    private IReadOnlyList<Excise.App.Models.XfaRowSection> _xfaRowSections = [];

    /// <summary>
    /// The repeating sections of the dynamic XFA form this session can fill, for the Form rows panel
    /// (#2032); empty for any other document.
    /// </summary>
    public IReadOnlyList<Excise.App.Models.XfaRowSection> XfaRowSections
    {
        get => _xfaRowSections;
        private set
        {
            this.RaiseAndSetIfChanged(ref _xfaRowSections, value);
            this.RaisePropertyChanged(nameof(HasXfaRowSections));
        }
    }

    /// <summary>The open form has a repeating section: the Form rows panel shows.</summary>
    public bool HasXfaRowSections => _xfaRowSections.Count > 0;

    private static readonly string[] DefaultChoiceOptions = { "Option 1", "Option 2" };

    /// <summary>Read the sections again: on open, close, and after every change that lays the form out.</summary>
    internal void RefreshXfaRowSections()
    {
        try
        {
            XfaRowSections = XfaRowService.Describe(_host.PdfCoreDocument);
        }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex))
        {
            // The panel must never stop a document opening or a fill.
            _logger.LogWarning(ex, "Listing the XFA form's repeating sections failed");
            XfaRowSections = [];
        }
    }

    /// <summary>Empty the panel (the document is closing or another is opening).</summary>
    internal void ClearXfaRowSections() => XfaRowSections = [];

    /// <summary>
    /// Asks the view to scroll to a form row (#2553). The page has already been changed to the row's.
    /// </summary>
    public event EventHandler<PdfPageRect>? XfaRowRevealRequested;

    /// <summary>
    /// Add a row after the last one of <paramref name="section"/> (#2032) and go to it: it is often on
    /// another page or further down this one, and the reader then saw no change (#2553).
    /// </summary>
    internal async Task AddXfaRowAsync(Excise.App.Models.XfaRowSection section)
    {
        if (!await ChangeXfaRowsAsync(UiText.Format(Strings.AddARowTo2, section.Title), document => Excise.Xfa.XfaFormWork.ChangeRow(document, section.Expression, add: true)))
            return;
        // A section with no rows yet is named without an index, and one with rows by its first row.
        var name = WithoutIndex(section.Expression);
        if (XfaRowSections.FirstOrDefault(s => WithoutIndex(s.Expression) == name)?.Rows is [.., var added])
            ShowXfaRow(added);

        static string WithoutIndex(string expression)
            => expression.EndsWith(']') ? expression[..expression.LastIndexOf('[')] : expression;
    }

    /// <summary>Go to the page <paramref name="row"/> is on and scroll to it (#2553).</summary>
    internal void ShowXfaRow(Excise.App.Models.XfaRow row)
    {
        if (row.Area is not { } area || area.PageNumber > (_host.PdfCoreDocument?.PageCount ?? 0))
            return;
        _host.JumpToPage(area.PageNumber - 1);
        XfaRowRevealRequested?.Invoke(this, area);
    }

    /// <summary>Remove <paramref name="row"/> and its values (#2032).</summary>
    internal Task RemoveXfaRowAsync(Excise.App.Models.XfaRow row)
        => ChangeXfaRowsAsync(UiText.Format(Strings.RemoveOf2, row.Label, row.SectionTitle), document => Excise.Xfa.XfaFormWork.ChangeRow(document, row.SomPath, add: false));

    /// <summary>
    /// One row change, as a field fill of the form is made: the /P fill gate, the engine's change and
    /// one layout, the edit counted for Save and recorded for Undo, then the view rebuilt. A refusal
    /// changes nothing and says why. Undo and redo put the form data back exactly as it was before and
    /// after the change. Returns whether the rows changed.
    /// </summary>
    private async Task<bool> ChangeXfaRowsAsync(string description, Func<PdfDocument, Excise.Xfa.XfaFormWork> change)
    {
        if (_host.PdfCoreDocument is not { } document)
            return false;
        if (!_host.EnsureDocumentPermission(DocumentAction.FillForms, Strings.ChangingFormRows))
            return false;

        try
        {
            await XfaRuns.RunAsync(() => change(document), async done =>
            {
                _fileState.FormFieldEditsCount++;
                NotifyFormDirtyStateChanged();
                _history.Push(
                    description,
                    undo: () => RestoreXfaDataAsync(document, done.Before, dirtyDelta: -1),
                    redo: () => RestoreXfaDataAsync(document, done.After, dirtyDelta: +1));
                _logger.LogInformation("{Change}", description);
                await ShowXfaChangeAsync(document);
            });
            return true;
        }
        catch (OperationCanceledException)
        {
            return false; // the document was closed
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "XFA row change refused");
            _toastService.ShowError(Strings.TheFormRowsWereNOTChanged, ex.Message);
            await _host.RefreshAfterContentChangeAsync(); // an entry before this one left the drawing to it
            return false;
        }
    }

    /// <summary>Undo or redo of a row change, or of a fill whose scripts changed other fields (#2690).</summary>
    private async Task RestoreXfaDataAsync(PdfDocument document, Excise.Xfa.XfaDataSnapshot snapshot, int dirtyDelta)
    {
        if (!ReferenceEquals(_host.PdfCoreDocument, document))
            throw new InvalidOperationException(Strings.TheFormHasBeenClosedOr);
        await XfaRuns.RunAsync(() => Excise.Xfa.XfaFormWork.Restore(document, snapshot), _ => Task.CompletedTask);
        _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount + dirtyDelta);
        NotifyFormDirtyStateChanged();
        await ShowXfaChangeAsync(document);
    }

    /// <summary>
    /// The form was laid out again, which ran its calculations: list its rows again, bring its notice up to
    /// date, and say which of its scripts did not finish since the last time (#2689).
    /// </summary>
    /// <param name="warnings">What the form's checks say about the value just given to <paramref name="filled"/>.</param>
    /// <param name="pressed">A button was pressed; no field was filled.</param>
    private void AfterXfaLayout(PdfDocument document, string? filled, IReadOnlyList<string> warnings, bool pressed = false)
    {
        RefreshXfaRowSections();
        _host.RefreshXfaWarnings();

        // One notice for all of it, because the next one takes its place. All of this is the form's own text.
        var session = document.XfaFillSession;
        var problems = Shown(session?.TakeNewScriptProblems());
        var messages = Shown(session?.TakeNewMessages());
        if (problems.Count > 0)
            _logger.LogWarning("XFA form scripts did not finish: {Problems}", string.Join("; ", problems));
        string kept = Strings.TheValueIsKeptTheForm;
        if (warnings.Count > 0)
        {
            _toastService.ShowWarning($"'{ShownFieldName(filled!)}': {warnings[0]}",
                Lines([.. warnings, kept, .. Titled(ScriptProblemToastTitle, problems), .. Titled(FormMessageToastTitle, messages)]));
        }
        else if (problems.Count > 0)
        {
            _toastService.ShowWarning(pressed ? ButtonProblemToastTitle : ScriptProblemToastTitle, Lines([.. problems, .. Titled(FormMessageToastTitle, messages)]));
        }
        else if (messages.Count > 0)
        {
            _toastService.ShowInfo(FormMessageToastTitle, Lines(messages));
        }

        static IEnumerable<string> Titled(string title, IReadOnlyList<string> lines) => lines.Count == 0 ? [] : [title + ":", .. lines];
        static string Lines(IEnumerable<string> lines) => string.Join(Environment.NewLine, lines);
    }

    /// <summary>Text of the form for a notice: made safe to show, and only the first few lines.</summary>
    internal static IReadOnlyList<string> Shown(IReadOnlyList<string>? lines)
    {
        const int shown = 5;
        var safe = (lines ?? []).Select(Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay).ToList();
        return safe.Count > shown ? [.. safe.Take(shown), UiText.Format(Strings.AndMore2, safe.Count - shown)] : safe;
    }

    /// <summary>#2754: what a script of the form shows the person.</summary>
    internal static string FormMessageToastTitle => Strings.TheFormSays;

    /// <summary>#2878: the title of a question a script of the form asks.</summary>
    internal static string FormQuestionTitle => Strings.TheFormAsks;

    /// <summary>#2878: the script of a button pressed failed, and what it changed was undone.</summary>
    internal static string ButtonProblemToastTitle => Strings.ThisButtonDidNotFinishIts;

    /// <summary>#2689: a formula, or a script a fill set off (#2690), failed.</summary>
    internal static string ScriptProblemToastTitle => Strings.PartOfTheFormMayNot;

    /// <summary>
    /// Called by MainWindow when the viewer raises FormFieldRectDrawn.
    /// Materialises a real form field via the AcroFormAuthoring API and
    /// refreshes the on-screen overlay so the new field is immediately
    /// editable.
    /// </summary>
    public void OnFormFieldRectDrawn(PdfRectangle rect, int pageNumber)
    {
        if (_host.PdfCoreDocument == null) return;

        // #642, #1829: creating form fields needs /P bits 4 and 6 (Table 22).
        if (!_host.EnsureDocumentPermission(DocumentAction.CreateFormField, Strings.AddingAFormField))
        {
            return;
        }

        try
        {
            var name = NextUniqueFieldName(_host.PdfCoreDocument, FormAuthoringFieldType);
            AddFormFieldToDocument(_host.PdfCoreDocument, FormAuthoringFieldType, pageNumber, rect, name);

            _fileState.FormFieldEditsCount++;
            this.RaisePropertyChanged(nameof(CurrentPageFormFields));
            NotifyFormDirtyStateChanged();
            _host.ReportFieldsChanged([pageNumber]);

            // #1811: undo removes the field again; redo authors the same field under the same name.
            var authoredType = FormAuthoringFieldType;
            _history.Push(UiText.Format(Strings.AddFormField, Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(name)),
                () => RemoveAuthoredFieldsAsync(new[] { name }),
                () => ReauthorFieldAsync(authoredType, pageNumber, rect, name));
            _logger.LogInformation("Added {Type} field '{Name}' to page {Page}",
                FormAuthoringFieldType, name, pageNumber);
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to add form field at page {Page}", pageNumber);
            _toastService.ShowError(Strings.TheFieldWasNotAdded, ex.Message);
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// Run the auto-detector on the current document and apply suggestions. Every page is read beside the
    /// window (#2896), and read again when the document changed meanwhile.
    /// </summary>
    public async Task<int> AutoDetectAndApplyFormFieldsAsync()
    {
        if (_host.PdfCoreDocument is not { } document) return 0;

        // #642, #1829: creating form fields needs /P bits 4 and 6 (Table 22).
        if (!_host.EnsureDocumentPermission(DocumentAction.CreateFormField, Strings.AddingAutoDetectedFormFields))
        {
            return 0;
        }

        var suggestions = await FindFieldsAsync(document);
        if (suggestions.Count == 0) return 0;

        var namesBefore = FieldNames(document);
        var count = PdfFormAutoDetector.Apply(document, suggestions);
        if (count > 0)
        {
            _fileState.FormFieldEditsCount += count;
            this.RaisePropertyChanged(nameof(CurrentPageFormFields));
            NotifyFormDirtyStateChanged();
            _host.ReportFieldsChanged(suggestions.Select(s => s.PageNumber).ToHashSet());

            // #1811: the fields the detector added are the names that were not there before.
            var added = FieldNames(document).Except(namesBefore, StringComparer.Ordinal).ToArray();
            if (added.Length > 0)
            {
                _history.Push(UiText.Format(Strings.AutoDetectFormFieldS2, added.Length),
                    () => RemoveAuthoredFieldsAsync(added),
                    () => ReapplyAutoDetectedAsync(suggestions));
            }
            _logger.LogInformation("Auto-detected and added {Count} form field(s)", count);
        }

        return count;
    }

    /// <summary>What the detector finds in the document as it is when this returns.</summary>
    private async Task<IReadOnlyList<SuggestedField>> FindFieldsAsync(PdfDocument document)
    {
        var looking = Strings.LookingForFormFields;
        _host.OperationStatus = looking;
        try
        {
            while (true)
            {
                await _host.DocumentReadyAsync();
                if (!ReferenceEquals(document, _host.PdfCoreDocument))
                    return []; // closed, or saved and opened again
                var revision = _fileState.Revision;
                var suggestions = await Task.Run(() => PdfFormAutoDetector.Scan(document));
                await _host.DocumentReadyAsync(); // a save can have started
                if (revision == _fileState.Revision && ReferenceEquals(document, _host.PdfCoreDocument))
                    return suggestions;
            }
        }
        finally
        {
            if (_host.OperationStatus == looking)
                _host.OperationStatus = string.Empty;
        }
    }

    private static string[] FieldNames(PdfDocument document) =>
        document.GetAcroForm()?.Fields.Select(f => f.FullName).ToArray() ?? Array.Empty<string>();

    private bool _isFormsToolbarVisible;

    /// <summary>
    /// View ▸ Toolbars ▸ Forms (#2410): a toolbar row with Form Authoring and Auto-detect Fields,
    /// which left the main toolbar. Off by default; persisted in <c>window.json</c>.
    /// </summary>
    public bool IsFormsToolbarVisible
    {
        get => _isFormsToolbarVisible;
        set => this.RaiseAndSetIfChanged(ref _isFormsToolbarVisible, value);
    }

    /// <summary>View ▸ Toolbars ▸ Forms.</summary>
    private void ToggleFormsToolbar() => IsFormsToolbarVisible = !IsFormsToolbarVisible;

    /// <summary>Another page is shown: its fields are other ones.</summary>
    internal void RaisePageFields() => this.RaisePropertyChanged(nameof(CurrentPageFormFields));

    /// <summary>Another document is open, or its form was laid out: whether it has fields may have changed.</summary>
    internal void RaiseHasFormFields() => this.RaisePropertyChanged(nameof(HasFormFields));

    /// <summary>Undo of an authored field: remove it from the document, then rebuild the view.</summary>
    private async Task RemoveAuthoredFieldsAsync(IReadOnlyList<string> names)
    {
        if (_host.PdfCoreDocument is { } document)
        {
            foreach (var name in names)
                document.RemoveField(name);
        }

        _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount - names.Count);
        this.RaisePropertyChanged(nameof(CurrentPageFormFields));
        NotifyFormDirtyStateChanged();
        await _host.RefreshKeepingReadingPositionAsync();
    }

    /// <summary>Redo of an authored field: the same type, place and name.</summary>
    private async Task ReauthorFieldAsync(PdfFieldType type, int pageNumber, PdfRectangle rect, string name)
    {
        if (_host.PdfCoreDocument is { } document)
            AddFormFieldToDocument(document, type, pageNumber, rect, name);

        _fileState.FormFieldEditsCount++;
        this.RaisePropertyChanged(nameof(CurrentPageFormFields));
        NotifyFormDirtyStateChanged();
        await _host.RefreshKeepingReadingPositionAsync();
    }

    /// <summary>Redo of Auto-Detect: apply the same suggestions again.</summary>
    private async Task ReapplyAutoDetectedAsync(IReadOnlyList<SuggestedField> suggestions)
    {
        var applied = _host.PdfCoreDocument is { } document
            ? PdfFormAutoDetector.Apply(document, suggestions)
            : 0;

        _fileState.FormFieldEditsCount += applied;
        this.RaisePropertyChanged(nameof(CurrentPageFormFields));
        NotifyFormDirtyStateChanged();
        await _host.RefreshKeepingReadingPositionAsync();
    }

    private static void AddFormFieldToDocument(
        PdfDocument document,
        PdfFieldType type,
        int pageNumber,
        PdfRectangle rect,
        string name)
    {
        switch (type)
        {
            case PdfFieldType.Text:
                document.AddTextField(pageNumber, rect, name);
                break;
            case PdfFieldType.Button:
                document.AddCheckBox(pageNumber, rect, name);
                break;
            case PdfFieldType.Signature:
                document.AddSignatureField(pageNumber, rect, name);
                break;
            case PdfFieldType.Choice:
                // Choice fields need /Opt; default to two placeholder options
                // so the field is addressable from the GUI.
                document.AddChoiceField(pageNumber, rect, name, DefaultChoiceOptions);
                break;
            default:
                throw new NotSupportedException($"Unsupported form field type: {type}");
        }
    }

    private void NotifyFormDirtyStateChanged() => _host.RaiseDirtyStateChanged();

    /// <summary>
    /// A field refused a typed value (#1671) — the text has characters the
    /// field's font cannot represent. The viewer has already put the stored
    /// value back, so what is on screen is what will be saved; this is the
    /// only place the user is told the typed value was NOT kept.
    /// </summary>
    public void OnFormFieldEditRejected(string fieldName, string message)
    {
        _logger.LogWarning("Form field '{Field}' refused an edit: {Message}",
            Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(fieldName), message);
        var shownName = ShownFieldName(fieldName);
        _toastService.ShowError(
            UiText.Format(Strings.ValueForWasNOTSaved, shownName),
            ShownRefusal(message, fieldName, shownName));
    }

    /// <summary>
    /// What to call a field in a message (#2641): its label, a dynamic XFA field's caption, or its own name
    /// without the <c>[0]</c> indices; never the whole dotted path, which the log keeps.
    /// </summary>
    private string ShownFieldName(string fullName)
    {
        PdfField? field = null;
        try { field = _host.PdfCoreDocument?.GetAcroForm()?.FindField(fullName); }
        catch (Exception ex) when (Excise.Objects.ExceptionPolicy.IsRecoverable(ex)) { /* The name alone will do. */ }
        var name = !string.IsNullOrWhiteSpace(field?.Tooltip) ? field.Tooltip.Trim()
            : field?.XfaEditInfo?.Label
            ?? System.Text.RegularExpressions.Regex.Replace(
                string.IsNullOrWhiteSpace(field?.PartialName) ? fullName : field.PartialName, @"\[\d+\]", string.Empty);
        return Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(name.Length > 0 ? name : fullName);
    }

    /// <summary>The engine's refusal without the field's path and the XFA terms (#2641).</summary>
    private static string ShownRefusal(string message, string fieldName, string shownName)
    {
        if (message.StartsWith($"Field '{fieldName}' of the XFA form was not filled: ", StringComparison.Ordinal))
            return Strings.ExciseCouldntPutThisValueIn;
        return message
            .Replace($"'{fieldName}'", $"'{shownName}'", StringComparison.Ordinal)
            .Replace(" of the XFA form", string.Empty, StringComparison.Ordinal)
            .Replace("the XFA choice list", "the list", StringComparison.Ordinal);
    }

    /// <summary>
    /// Undo/redo of a field edit: write the value into the field, then rebuild the
    /// viewer so the overlay shows what will be saved. Goes through
    /// <see cref="ApplyFormFieldValue"/>, never <see cref="OnFormFieldEdited"/>,
    /// so replay cannot re-enter the history. A field that refuses its value throws, so the step is not lost.
    /// </summary>
    private async Task ApplyFormFieldValueAsync(PdfField field, string? value, int dirtyDelta,
        IReadOnlyList<(PdfField Field, string? Value)> linked, FieldValueSource source)
    {
        SetFormFieldValue(field, value, source);
        // #2285: Undo of a check box edit also puts back the boxes it switched off. Each goes
        // through SetValue, so the form's shared XFA value follows the last one restored.
        foreach (var (other, otherValue) in linked)
            ApplyFormFieldValue(other, otherValue, other.IsReadOnly ? FieldValueSource.Calculated : FieldValueSource.Typed);
        _fileState.FormFieldEditsCount = Math.Max(0, _fileState.FormFieldEditsCount + dirtyDelta);
        NotifyFormDirtyStateChanged();
        // The page draws a check box's state (#2286) and a field's text (#2537).
        await _host.RefreshAfterContentChangeAsync();
    }

    /// <summary>Where a value to set comes from, which decides how the field takes it.</summary>
    private enum FieldValueSource
    {
        /// <summary>Text a person typed, or chose.</summary>
        Typed,

        /// <summary>A total the form calculated (#2369): it is set although the user may not type in it.</summary>
        Calculated,

        /// <summary>What the field held before (Undo).</summary>
        Held,
    }

    private void ApplyFormFieldValue(PdfField field, string? value, FieldValueSource source)
    {
        try
        {
            SetFormFieldValue(field, value, source);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            _logger.LogWarning(ex, "Failed to set form field '{Field}'",
                Excise.Objects.Primitives.UnicodeTextSafety.EscapeForDisplay(field.FullName));

            // #1671: an ArgumentException here is the field refusing text it
            // cannot represent — the saved file will hold the OLD value, and a
            // log line is not telling the user that.
            if (ex is ArgumentException)
                OnFormFieldEditRejected(field.FullName, ex.Message);
        }
    }

    private bool IsDynamicXfaField(PdfField field) =>
        _host.PdfCoreDocument is { } document && Excise.Xfa.XfaDynamicFill.IsSessionField(document, field);

    /// <summary><see cref="ApplyFormFieldValue"/>, throwing when the field refuses the value.</summary>
    private static void SetFormFieldValue(PdfField field, string? value, FieldValueSource source)
    {
        // The object itself, never looked up by name (#1865).
        if (string.Equals(field.Value, value, StringComparison.Ordinal))
            return;
        switch (source)
        {
            case FieldValueSource.Calculated:
                field.RestoreValue(value);
                break;
            case FieldValueSource.Held:
            // Redo of a choice has the stored value too, which another option may show as its text.
            case FieldValueSource.Typed when field.FieldType == PdfFieldType.Choice:
                field.SetHeldValue(value);
                break;
            default:
                field.SetValue(value);
                break;
        }
    }

    internal async Task SaveFlattenedFormCopyAsync()
    {
        // The button and menu item are disabled without anything to fix, and their tooltip says why (#2459).
        if (!_documentService.IsDocumentLoaded || !_host.CanSaveFlattenedCopy)
            return;

        var marked = await _outgoing.AskAsync();
        if (marked == MarkedAreasDecision.Cancel)
            return;

        var file = await _filePicker.SaveFileAsync(new SaveFileRequest
        {
            Title = Strings.SaveFlattenedCopy,
            DefaultExtension = "pdf",
            SuggestedFileName = SuggestFlattenedFormFilename(_host.CurrentFilePath),
            SuggestedStartDirectory = SuggestedStartDirectoryOf(_host.CurrentFilePath),
            Filters = new[] { FilePickerFilters.Pdf },
        });

        if (file is not { Length: > 0 } filePath)
            return;

        await WriteFlattenedFormCopyAsync(filePath, marked);
    }

    public async Task SaveFlattenedFormCopyAsAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("File path cannot be empty", nameof(filePath));

        if (_documentService.GetCurrentDocument() == null)
            return;

        var marked = await _outgoing.AskAsync();
        if (marked != MarkedAreasDecision.Cancel)
            await WriteFlattenedFormCopyAsync(filePath, marked);
    }

    private async Task WriteFlattenedFormCopyAsync(string filePath, MarkedAreasDecision marked)
    {
        // #2589: the open document keeps its form and signatures, so its own file must keep them too.
        if (_host.CurrentFilePath is { Length: > 0 } openPath && EditingStateText.SamePath(filePath, openPath))
        {
            _toastService.ShowError(
                Strings.TheCopyWasNotSaved,
                Strings.ThatIsTheOpenDocumentsOwn);
            return;
        }

        using var copy = await _outgoing.PrepareAsync(marked, alwaysCopy: true);
        if (copy == null)
            return;
        // Read now: the document can be edited or closed while the copy is written.
        var certification = copy.Original.CertificationRemovals?.ToArray();
        var keepsMarks = marked == MarkedAreasDecision.Keep && _outgoing.CountMarks() > 0;
        var signatures = 0;
        await _outgoing.WriteAsync(() => signatures = FlattenAndSave(copy, filePath));
        _host.ReportCertificationRemovals(certification);   // #2024
        // The report is a modal dialog; the message comes after it, so its button can be pressed.
        await _outgoing.ReportAsync(copy, filePath);
        // #2589: the document stays open, with its fields to fill and its signatures to move.
        _toastService.ShowSuccess(
            Strings.FlattenedCopySaved,
            keepsMarks
                ? Strings.ItStillContainsTheMarkedContent
                : signatures > 0 ? UiText.Format(Strings.ThisDocumentIsNotChanged, SignatureText.RemovedFromCopy(signatures))
                : UiText.Format(Strings.SavedToThisDocumentIsNot, Path.GetFileName(filePath)),
            ToastService.ToastAction.Open(filePath, _host.OpenSavedFileAsync));
    }

    /// <summary>Runs beside the window, on the private copy alone. Returns how many signatures it took out.</summary>
    private static int FlattenAndSave(OutgoingCopy copy, string filePath)
    {
        // Marks are applied before the fields are drawn into the page: redaction removes a marked
        // field's whole value, and drawn text clipped by the field's box would outlive an area mark.
        var flattenedCopy = copy.Document;
        // #2028: fields excise generated for a dynamic XFA form are stamped from their own appearance first.
        // An /AcroForm without fields is not a form: a FreeText annotation keeps its /DR there (#2504).
        var isForm = flattenedCopy.GetAcroForm() is { Fields.Count: > 0 };
        isForm |= Excise.Xfa.PdfXfaLayout.FlattenGeneratedXfaFields(flattenedCopy, forRedaction: false) != null;
        // Before the form goes: the flattened copy cannot match a signature, and its box is no use without a form.
        var signatures = VoidedSignatures.Remove(flattenedCopy, keepsBoxes: false, []);
        if (isForm)
            flattenedCopy.FlattenAcroForm();
        // #2589: last, so a signature stays on top of the field it was put in.
        PdfSignaturePictures.FixInPlace(flattenedCopy);
        // #643: an encrypted source's flattened copy stays encrypted with the
        // same parameters and password. (The in-memory round-trip above is
        // plaintext by design; encryption is re-applied on the final write.)
        flattenedCopy.Save(filePath, copy.Encryption);
        return signatures;
    }

    // #1973: a picker's SuggestedFileName is a bare name; the folder travels in
    // SuggestedStartDirectory. Returning a full path here put the whole path in
    // the panel's name field.
    internal static string SuggestFlattenedFormFilename(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return "document_flattened.pdf";

        var name = Path.GetFileNameWithoutExtension(currentFilePath);
        var extension = Path.GetExtension(currentFilePath);
        return $"{name}_flattened{(string.IsNullOrEmpty(extension) ? ".pdf" : extension)}";
    }

    /// <summary>The folder of <paramref name="currentFilePath"/>, or null when there is none.</summary>
    internal static string? SuggestedStartDirectoryOf(string currentFilePath)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath))
            return null;
        var directory = Path.GetDirectoryName(currentFilePath);
        return string.IsNullOrWhiteSpace(directory) ? null : directory;
    }

    private static string NextUniqueFieldName(PdfDocument doc, PdfFieldType type)
    {
        var prefix = type switch
        {
            PdfFieldType.Text => Strings.Text,
            PdfFieldType.Button => Strings.Checkbox,
            PdfFieldType.Choice => Strings.Choice,
            PdfFieldType.Signature => Strings.Signature,
            _ => Strings.Field,
        };
        var existing = doc.GetAcroForm()?.Fields.Select(f => f.FullName).ToHashSet()
            ?? new HashSet<string>();
        for (int i = 1; i < 10_000; i++)
        {
            var name = $"{prefix}{i}";
            if (!existing.Contains(name)) return name;
        }

        return $"{prefix}{Guid.NewGuid():N}".Substring(0, 16);
    }
}
