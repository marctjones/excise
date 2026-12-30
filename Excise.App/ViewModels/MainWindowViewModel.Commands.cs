using Microsoft.Extensions.Logging;
using ReactiveUI;
using System;
using System.Reactive;
using Excise.App.Models;
using Excise.Objects.Encryption;
using Excise.App.Services.Input;
using Excise.Avalonia.Controls;

namespace Excise.App.ViewModels;

internal partial class MainWindowViewModel
{
    internal WindowShortcutActions WindowShortcuts { get; private set; } = null!;
    internal WindowModeActions WindowMode { get; private set; } = null!;

    // Mode indicator for status bar.
    public string CurrentModeText => WindowMode.CurrentModeText;

    /// <summary>
    /// The status bar's mode word names the view mode, not a tool, so a click on it switches
    /// continuous scrolling.
    /// </summary>
    public bool IsViewModeShown => WindowMode.IsViewModeShown;

    /// <summary>Tooltip of the status bar's view-mode button.</summary>
    public string ViewModeToolTip => WindowMode.ViewModeToolTip;

    /// <summary>
    /// Key of the armed annotation tool ("Markup.Highlight", "Path.Line", "Shape.Square",
    /// "StickyNote"), or null. The toolbar row and the palette bind each tool button's
    /// <c>active</c> class to it (#1797).
    /// </summary>
    public string? ArmedAnnotationTool => WindowMode.ArmedAnnotationTool;

    public ReactiveCommand<Unit, Unit> OpenFileCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFileCommand { get; private set; } = null!;
    // #2411: each page command acts on the pages selected in the thumbnails, or on the
    // current page when none are selected.

    public ReactiveCommand<Unit, Unit> ToggleRedactionModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyRedactionCommand { get; private set; } = null!;
    public ReactiveCommand<Guid, Unit> RemovePendingRedactionCommand { get; private set; } = null!;

    /// <summary>Remove every mark made from one search (#2568).</summary>
    public ReactiveCommand<PendingRedactionGroup, Unit> RemovePendingRedactionGroupCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ClearAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ApplyAllRedactionsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleFormAuthoringModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleTypewriterModeCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> DiscardPendingTypewriterEditsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> GoToNextPendingTypewriterEditCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> SetTypewriterColorCommand { get; private set; } = null!;

    /// <summary>#2410 — View ▸ Toolbars ▸ Forms (Form Authoring and Auto-detect Fields).</summary>
    public ReactiveCommand<Unit, Unit> ToggleFormsToolbarCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ToggleRevealHiddenTextCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, int> AutoDetectFieldsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> SaveFlattenedFormCopyCommand { get; private set; } = null!;

    /// <summary>#2032: add a row to a repeating section of the dynamic XFA form (the Form rows panel).</summary>
    public ReactiveCommand<Excise.App.Models.XfaRowSection, Unit> AddXfaRowCommand { get; private set; } = null!;

    /// <summary>#2032: remove one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> RemoveXfaRowCommand { get; private set; } = null!;

    /// <summary>#2553: go to one row of a repeating section of the dynamic XFA form.</summary>
    public ReactiveCommand<Excise.App.Models.XfaRow, Unit> ShowXfaRowCommand { get; private set; } = null!;

    /// <summary>Mark the selected text as a pending redaction (the right-click menu's Redact, #1659).</summary>
    public ReactiveCommand<Unit, Unit> RedactSelectionCommand { get; private set; } = null!;

    public ReactiveCommand<Unit, Unit> SaveAsCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> CloseDocumentCommand { get; private set; } = null!;
    public ReactiveCommand<Unit, Unit> ExitCommand { get; private set; } = null!;
    public ReactiveCommand<string, Unit> LoadRecentFileCommand { get; private set; } = null!;

    private void InitializeCommands()
    {
        _logger.LogDebug("Setting up ReactiveUI commands");

        InitializeFileAndPageCommands();
        InitializeRedactionCommands();
        InitializeEditingModeCommands();
        InitializeViewAndNavigationCommands();
        InitializeDocumentUtilityCommands();
        InitializeViewerEventCommands();
    }

    // The viewer's events, bound in MainWindow.axaml rather than forwarded from code-behind
    // (#2431). Typewriter, form-field, sticky-note and internal-link events bind to the
    // commands of the feature that owns them (Typewriter, FormFields, StickyNotes, Navigation).
    public ReactiveCommand<RedactionDrawnEventArgs, Unit> RedactionDrawnCommand { get; private set; } = null!;

    private void InitializeViewerEventCommands()
    {
        RedactionDrawnCommand = ViewerEventCommand.Create<RedactionDrawnEventArgs>(e => OnRedactionAreaDrawn(e.PageArea));
    }

    private void InitializeFileAndPageCommands()
    {
        OpenFileCommand = ReactiveCommand.CreateFromTask(DocumentOpen.OpenFileAsync);
        SaveFileCommand = ReactiveCommand.CreateFromTask(async () => { await DocumentSave.SaveFileAsync(); });
    }

    private void InitializeRedactionCommands()
    {
        ToggleRedactionModeCommand = ReactiveCommand.Create(ToggleRedactionMode);
        ApplyRedactionCommand = ReactiveCommand.CreateFromTask(MarkCurrentRedactionAsync);
        RemovePendingRedactionCommand = ReactiveCommand.Create<Guid>(RemovePendingRedaction);
        RemovePendingRedactionGroupCommand = ReactiveCommand.Create<PendingRedactionGroup>(RemovePendingRedactionGroup);
        ClearAllRedactionsCommand = ReactiveCommand.Create(ClearAllRedactions);
        ApplyAllRedactionsCommand = ReactiveCommand.CreateFromTask(ApplyAllRedactionsAsync);

        ApplyRedactionCommand.ThrownExceptions.Subscribe(ex =>
            _logger.LogError(ex, "ApplyRedactionCommand threw exception"));
    }

    private void InitializeEditingModeCommands()
    {
        ToggleFormAuthoringModeCommand = ReactiveCommand.Create(() =>
        {
            // #642, #1829: creating or modifying form fields needs /P bits 4 and 6 (Table 22).
            // Block on entering the mode; leaving it is free.
            if (!IsFormAuthoringMode && !Permissions.EnsureDocumentPermission(DocumentAction.CreateFormField, Strings.FormAuthoring2))
            {
                return;
            }

            IsFormAuthoringMode = !IsFormAuthoringMode;
        });
        ToggleTypewriterModeCommand = ReactiveCommand.Create(ToggleTypewriterMode);
        DiscardPendingTypewriterEditsCommand = ReactiveCommand.Create(DiscardPendingTypewriterEdits);
        GoToNextPendingTypewriterEditCommand = ReactiveCommand.Create(GoToNextPendingTypewriterEdit);
        SetTypewriterColorCommand = ReactiveCommand.Create<string>(hex => SetTypewriterColor(hex));
    }

    private void InitializeViewAndNavigationCommands()
    {
        ToggleFormsToolbarCommand = ReactiveCommand.Create(ToggleFormsToolbar);
        ToggleRevealHiddenTextCommand = ReactiveCommand.Create(() => { RevealHiddenText = !RevealHiddenText; });
        RedactSelectionCommand = ReactiveCommand.CreateFromTask(RedactSelectionAsync);
    }

    private void InitializeDocumentUtilityCommands()
    {
        AutoDetectFieldsCommand = ReactiveCommand.CreateFromTask(AutoDetectAndApplyFormFieldsAsync);
        SaveFlattenedFormCopyCommand = ReactiveCommand.CreateFromTask(SaveFlattenedFormCopyAsync);
        AddXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRowSection>(section => FormFields.AddXfaRowAsync(section));
        RemoveXfaRowCommand = ReactiveCommand.CreateFromTask<Excise.App.Models.XfaRow>(row => FormFields.RemoveXfaRowAsync(row));
        ShowXfaRowCommand = ReactiveCommand.Create<Excise.App.Models.XfaRow>(row => FormFields.ShowXfaRow(row));

        SaveAsCommand = ReactiveCommand.CreateFromTask(DocumentSave.SaveAsAsync);
        // #1233: both of these destroy unsaved edits, so both are async now —
        // they have to await the unsaved-changes prompt before proceeding.
        CloseDocumentCommand = ReactiveCommand.CreateFromTask(DocumentClose.CloseDocumentAsync);
        ExitCommand = ReactiveCommand.CreateFromTask(DocumentClose.ExitAsync);
        LoadRecentFileCommand = ReactiveCommand.CreateFromTask<string>(DocumentOpen.LoadRecentFileAsync);
    }

    /// <summary>
    /// Runs the command a window shortcut stands for (#1962: which key is which shortcut, with
    /// its modifier precedence and editor guards, is <c>WindowShortcutResolver</c>'s). The window
    /// moves focus into the search box after <see cref="WindowShortcut.ToggleSearch"/>.
    /// </summary>
    internal void ExecuteWindowShortcut(WindowShortcut action) =>
        WindowShortcuts.Execute(action);
}
