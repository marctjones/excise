using System;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// The Help menu: About, Keyboard Shortcuts and the user guide. Moved out of the main
/// view-model (#2381).
/// </summary>
internal sealed class HelpActions
{
    private readonly ILogger _logger;
    private readonly IDialogPresenter _dialogs;

    public HelpActions(ILogger logger, IDialogPresenter dialogs)
    {
        _logger = logger;
        _dialogs = dialogs;
    }

    internal void ShowAbout()
    {
        _logger.LogInformation("About dialog requested");
        // The rich About window with the embedded third-party-license manifest.
        _dialogs.ShowAbout();
    }

    // Menu accelerators are Cmd on macOS; the tab shortcuts stay Ctrl there.
    // Notation (glyphs vs "Ctrl+") lives in ShortcutNotation (#1806).
    // #2495: rows are (action, keys), shown as a table; where a key works lives in the action text.
    internal static Models.KeyboardShortcutSheet KeyboardShortcuts(bool mac)
    {
        string K(string chord) => Services.ShortcutNotation.Format(chord, mac);
        string C(string id) => Services.Input.CommandShortcutPolicy.GetDisplayText(Excise.Core.Automation.PdfCommandRegistry.Get(id), mac)!;
        static Models.KeyboardShortcutRow R(string action, string keys) => new(action, keys);
        static Models.KeyboardShortcutGroup G(string title, string? note, params Models.KeyboardShortcutRow[] rows) => new(title, rows, note);
        return new Models.KeyboardShortcutSheet(
        [
            G(Strings.File, null,
                R(Strings.OpenPDF, C(Excise.Core.Automation.PdfCommandIds.Open)),
                R(Strings.OpenInNewTab, C(Excise.Core.Automation.PdfCommandIds.OpenInNewTab)),
                R(Strings.Save, C(Excise.Core.Automation.PdfCommandIds.Save)),
                R(Strings.SaveAs, C(Excise.Core.Automation.PdfCommandIds.SaveAs)),
                R(Strings.CloseDocument, C(Excise.Core.Automation.PdfCommandIds.CloseDocument)),
                // #2456: Quit on macOS is the application menu's ⌘Q.
                mac ? R(Strings.Quit, K("Primary+Q"))
                    : R(OperatingSystem.IsWindows() ? Strings.Exit : Strings.Quit, C(Excise.Core.Automation.PdfCommandIds.Exit))),
            G(Strings.Edit, null,
                R(Strings.Find, C(Excise.Core.Automation.PdfCommandIds.SearchOpen)),
                R(Strings.FindNext, C(Excise.Core.Automation.PdfCommandIds.SearchNext)),
                R(Strings.FindPrevious, C(Excise.Core.Automation.PdfCommandIds.SearchPrevious)),
                R(Strings.NextPreviousMatchInTheSearch, $"Enter / {K("Shift+Enter")}"),
                R(Strings.UseSelectionForFind, C(Excise.Core.Automation.PdfCommandIds.SearchUseSelection))),
            G(Strings.View, null,
                R(Strings.ZoomIn, C(Excise.Core.Automation.PdfCommandIds.ZoomIn)),
                R(Strings.ZoomOut, C(Excise.Core.Automation.PdfCommandIds.ZoomOut)),
                R(Strings.ActualSize2, C(Excise.Core.Automation.PdfCommandIds.ZoomActualSize)),
                R(Strings.FitWidth, C(Excise.Core.Automation.PdfCommandIds.ZoomFitWidth)),
                R(Strings.FitPage, C(Excise.Core.Automation.PdfCommandIds.ZoomFitPage)),
                R(Strings.ContinuousScroll, C(Excise.Core.Automation.PdfCommandIds.ToggleContinuousView)),
                R(Strings.FullScreen, C(Excise.Core.Automation.PdfCommandIds.ToggleFullScreen)),
                R(Strings.RotateViewLeftRight, $"{C(Excise.Core.Automation.PdfCommandIds.RotateViewLeft)} / {C(Excise.Core.Automation.PdfCommandIds.RotateViewRight)}"),
                R(Strings.OutlineSidebar, C(Excise.Core.Automation.PdfCommandIds.ToggleOutline)),
                R(Strings.ThumbnailsSidebar, C(Excise.Core.Automation.PdfCommandIds.ToggleThumbnails))),
            G(Strings.Navigation, null,
                R(Strings.NextPage, "PgDn, Space, Down"),
                R(Strings.PreviousPage, $"PgUp, {K("Shift+Space")}, Up"),
                R(Strings.FirstLastPage, "Home / End"),
                R(Strings.GoToPage, C(Excise.Core.Automation.PdfCommandIds.GoToPage)),
                R(Strings.BookmarkThisPage, C(Excise.Core.Automation.PdfCommandIds.BookmarkPage)),
                R(Strings.GoBack, C(Excise.Core.Automation.PdfCommandIds.GoBack)),
                R(Strings.GoForward, C(Excise.Core.Automation.PdfCommandIds.GoForward))),
            G(Strings.Keyboard, null,
                R(Strings.NextPreviousAreaToolbarSidebarPage, $"F6 / {K("Shift+F6")}"),
                R(Strings.MoveAlongAToolbar, "Left / Right")),
            G(Strings.Pages, Strings.PageCommandsActOnTheSelected,
                R(Strings.RotatePageLeftRightInThe, $"{C(Excise.Core.Automation.PdfCommandIds.RotateLeft)} / {C(Excise.Core.Automation.PdfCommandIds.RotateRight)}"),
                R(Strings.AddAThumbnailToThePage, K("Primary+Click")),
                R(Strings.ExtendThePageSelection, K("Shift+Click")),
                R(Strings.RemoveSelectedPagesInThumbnails, "Delete"),
                R(Strings.ClearThePageSelectionInThumbnails, "Esc")),
            G(Strings.Annotations, null,
                R(Strings.PutDownTheArmedTool, "Esc")),
            G(Strings.Tabs, null,
                R(Strings.NextPreviousDocumentTab, $"{K("Ctrl+Tab")} / {K("Ctrl+Shift+Tab")}"),
                R(Strings.NextPreviousDocumentTab, $"{K("Ctrl+PgDn")} / {K("Ctrl+PgUp")}")),
            G(Strings.Help, null,
                R(Strings.ExciseHelp, C(Excise.Core.Automation.PdfCommandIds.Documentation)),
                R(Strings.KeyboardShortcuts, C(Excise.Core.Automation.PdfCommandIds.KeyboardShortcuts))),
        ]);
    }

    internal void ShowKeyboardShortcuts()
    {
        _logger.LogInformation("Keyboard shortcuts dialog requested");
        _dialogs.ShowKeyboardShortcuts(KeyboardShortcuts(OperatingSystem.IsMacOS()));
    }

    /// <summary>The user guide (#2467). It is built into the app; nothing is opened outside it.</summary>
    internal void ShowDocumentation()
    {
        _logger.LogInformation("User guide requested");
        _dialogs.ShowUserGuide(Guide(OperatingSystem.IsMacOS()));
    }

    internal static Models.UserGuide Guide(bool mac, string resource = Models.UserGuide.ResourceName) => Models.UserGuide.Load(id =>
        Services.Input.CommandShortcutPolicy.GetDisplayText(Excise.Core.Automation.PdfCommandRegistry.Get(id), mac)
        ?? throw new InvalidOperationException($"The guide names a shortcut {id} does not have."), resource);
}
