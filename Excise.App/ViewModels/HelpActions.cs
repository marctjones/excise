using System;
using Excise.App.Services.Host;
using Microsoft.Extensions.Logging;

namespace Excise.App.ViewModels;

/// <summary>
/// The Help menu: About, Keyboard Shortcuts and Documentation. Moved out of the main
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
            G("File", null,
                R("Open PDF", C(Excise.Core.Automation.PdfCommandIds.Open)),
                R("Open in New Tab", C(Excise.Core.Automation.PdfCommandIds.OpenInNewTab)),
                R("Save", C(Excise.Core.Automation.PdfCommandIds.Save)),
                R("Save As", C(Excise.Core.Automation.PdfCommandIds.SaveAs)),
                R("Close Document", C(Excise.Core.Automation.PdfCommandIds.CloseDocument)),
                // #2456: Quit on macOS is the application menu's ⌘Q.
                mac ? R("Quit", K("Primary+Q"))
                    : R(OperatingSystem.IsWindows() ? "Exit" : "Quit", C(Excise.Core.Automation.PdfCommandIds.Exit))),
            G("Edit", null,
                R("Find", C(Excise.Core.Automation.PdfCommandIds.SearchOpen)),
                R("Find Next", C(Excise.Core.Automation.PdfCommandIds.SearchNext)),
                R("Find Previous", C(Excise.Core.Automation.PdfCommandIds.SearchPrevious)),
                R("Next / Previous Match (in the search box)", $"Enter / {K("Shift+Enter")}"),
                R("Use Selection for Find", C(Excise.Core.Automation.PdfCommandIds.SearchUseSelection))),
            G("View", null,
                R("Zoom In", C(Excise.Core.Automation.PdfCommandIds.ZoomIn)),
                R("Zoom Out", C(Excise.Core.Automation.PdfCommandIds.ZoomOut)),
                R("Actual Size", C(Excise.Core.Automation.PdfCommandIds.ZoomActualSize)),
                R("Fit Width", C(Excise.Core.Automation.PdfCommandIds.ZoomFitWidth)),
                R("Fit Page", C(Excise.Core.Automation.PdfCommandIds.ZoomFitPage)),
                R("Continuous Scroll", C(Excise.Core.Automation.PdfCommandIds.ToggleContinuousView)),
                R("Full Screen", C(Excise.Core.Automation.PdfCommandIds.ToggleFullScreen)),
                R("Rotate View Left / Right", $"{C(Excise.Core.Automation.PdfCommandIds.RotateViewLeft)} / {C(Excise.Core.Automation.PdfCommandIds.RotateViewRight)}"),
                R("Outline sidebar", C(Excise.Core.Automation.PdfCommandIds.ToggleOutline)),
                R("Thumbnails sidebar", C(Excise.Core.Automation.PdfCommandIds.ToggleThumbnails))),
            G("Navigation", null,
                R("Next Page", "PgDn, Space, Down"),
                R("Previous Page", $"PgUp, {K("Shift+Space")}, Up"),
                R("First / Last Page", "Home / End"),
                R("Go to Page", C(Excise.Core.Automation.PdfCommandIds.GoToPage)),
                R("Bookmark This Page", C(Excise.Core.Automation.PdfCommandIds.BookmarkPage)),
                R("Go Back", C(Excise.Core.Automation.PdfCommandIds.GoBack)),
                R("Go Forward", C(Excise.Core.Automation.PdfCommandIds.GoForward))),
            G("Keyboard", null,
                R("Next / Previous Area (toolbar, sidebar, page, find bar)", $"F6 / {K("Shift+F6")}"),
                R("Move along a toolbar", "Left / Right")),
            G("Pages", "Page commands act on the selected pages, or on the current page when none are selected.",
                R("Rotate Page Left / Right in the document", $"{C(Excise.Core.Automation.PdfCommandIds.RotateLeft)} / {C(Excise.Core.Automation.PdfCommandIds.RotateRight)}"),
                R("Add a thumbnail to the page selection", K("Primary+Click")),
                R("Extend the page selection", K("Shift+Click")),
                R("Remove selected pages (in Thumbnails)", "Delete"),
                R("Clear the page selection (in Thumbnails)", "Esc")),
            G("Annotations", null,
                R("Put down the armed tool", "Esc")),
            G("Tabs", null,
                R("Next / Previous Document Tab", $"{K("Ctrl+Tab")} / {K("Ctrl+Shift+Tab")}"),
                R("Next / Previous Document Tab", $"{K("Ctrl+PgDn")} / {K("Ctrl+PgUp")}")),
            G("Help", null,
                R("Documentation", C(Excise.Core.Automation.PdfCommandIds.Documentation)),
                R("Keyboard Shortcuts", C(Excise.Core.Automation.PdfCommandIds.KeyboardShortcuts))),
        ]);
    }

    internal void ShowKeyboardShortcuts()
    {
        _logger.LogInformation("Keyboard shortcuts dialog requested");
        _dialogs.ShowKeyboardShortcuts(KeyboardShortcuts(OperatingSystem.IsMacOS()));
    }

    /// <summary>
    /// Seam for #816: the real path hands the target to the OS default handler
    /// (via <see cref="Services.UrlOpener"/>), which is not an observable
    /// effect a headless test can assert on without actually launching a
    /// real external app/browser. Test-settable so
    /// <see cref="MainWindowViewModel.ShowDocumentationCommand"/> can be executed for real and
    /// the open request asserted without that side effect. Defaults to the
    /// real opener so production behaviour is unchanged.
    /// </summary>
    internal Action<string> DocumentationOpener { get; set; } =
        target => _ = Services.UrlOpener.OpenDocumentationAsync(target); // never throws; result is only "did the OS take it"

    internal void ShowDocumentation()
    {
        _logger.LogInformation("Documentation requested");

        try
        {
            var readmePath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "README.md");

            DocumentationOpener(System.IO.File.Exists(readmePath)
                ? readmePath
                : "https://github.com/marctjones/excise");
        }
#pragma warning disable CA1031 // UI boundary: the failure is logged and shown to the user; nothing above catches it (#2385)
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to open documentation");
        }
#pragma warning restore CA1031
    }
}
