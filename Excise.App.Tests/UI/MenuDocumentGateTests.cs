using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using AwesomeAssertions;
using Excise.App.Automation;
using Excise.App.Tests.Utilities;
using Excise.App.Views;
using Xunit;
using Excise.App.ViewModels;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2048: on Windows and Linux the in-window menu bar is the menu, and with no document open
/// every item that needs one must be disabled, as the macOS native menu already is
/// (<c>MacNativeMenuBuilder</c>). Fail-closed: every leaf item is document-only unless it is in
/// <see cref="AlwaysAvailable"/>, so an item added later without a gate turns this red.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class MenuDocumentGateTests
{
    /// <summary>Command ids that work with no document open.</summary>
    private static readonly HashSet<string> AlwaysAvailable =
    [
        "app.open", "app.openInNewTab", "app.exit", "app.preferences", "app.keyboardShortcuts", "app.documentation", "app.about",
        // Picks the PDFs to combine itself; no open document is involved.
        "document.combine",
        // #2587: the saved signature pictures are managed, not placed, without a document.
        "annotation.manageSignatures",
        // Certificates are made and trusted without a document.
        "tools.manageCertificates",
        // A session switch, not a document action: "stays on until you turn it off or quit".
        "document.enforceRestrictions",
        // Sidebar and overlay visibility are view preferences, untracked on macOS too.
        "view.toggleSidebar", "view.toggleThumbnails", "view.toggleAnnotations", "view.toggleDarkPages",
        "view.toggleCommentAnnotations", "view.toggleFieldAndLinkAnnotations", "view.toggleFormFieldHighlighting",
        "view.toggleAnnotationAuditMode", "view.toggleExtendedContent", "view.toggleAnnotationToolbar",
        "view.toggleFormsToolbar",
    ];

    /// <summary>
    /// Document-only items that need more than a document, so a freshly opened one leaves them
    /// disabled: an undo history, a focused text box, select-text mode, pending type-over edits,
    /// a page selection, a marked redaction, a printer, a document that restricts something (#2086), a form.
    /// </summary>
    private static readonly HashSet<string> NeedMoreThanADocument =
    [
        "edit.undo", "edit.redo", "edit.cut", "edit.paste", "edit.copyText",
        "search.useSelection", // #2456: a text selection
        "redaction.markAllMatches", // #2568: a searched text
        "typewriter.goToNextPendingEdit", "typewriter.discardPendingEdits",
        // #2411: the fixture has one page, which cannot be moved or removed.
        "document.movePagesEarlier", "document.movePagesLater", "document.movePagesTo", "document.removePages",
        "redaction.applyAll", "document.print", "document.printToPdf", "document.removeRestrictions",
        "view.resetRotation", // #2324: a turned view
        "view.goBack", "view.goForward", // #2314: need a jump to return from
        "form.saveFlattenedCopy", // #2448: needs a form to flatten
        // #2452: the sidebar offers these panes only when the document has an outline, comments or attachments.
        "view.toggleOutline", "view.toggleBookmarks", "view.toggleComments", "view.toggleAttachments",
        // #2493: nothing to list without attachments or signatures.
        "document.attachments", "tools.verifySignatures",
        "tools.invoiceData", // #2762: only when the file holds invoice XML
    ];

    [FixedAvaloniaFact]
    public async Task WithNoDocument_EveryDocumentOnlyMenuItemIsDisabled_AndOpeningOneEnablesThem()
    {
        var pdf = Path.Combine(Path.GetTempPath(), $"excise-2048-menu-{Guid.NewGuid():N}.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(pdf, "Menu gate");
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 800 };
        window.Show();
        try
        {
            await KeyboardTestHelpers.FlushDispatcherAsync();
            var items = LeafItems(window);
            items.Should().HaveCountGreaterThan(80, "the walk must reach the whole menu bar");

            var enabledWithoutDocument = items
                .Where(i => !AlwaysAvailable.Contains(Id(i)) && IsUsable(i))
                .Select(Describe)
                .ToList();
            enabledWithoutDocument.Should().BeEmpty("no document is open");
            items.Where(i => AlwaysAvailable.Contains(Id(i))).Should().OnlyContain(i => IsUsable(i),
                "these work with no document");

            await vm.LoadDocumentAsync(pdf);
            await KeyboardTestHelpers.FlushDispatcherAsync();

            var stillDisabled = items
                .Where(i => !AlwaysAvailable.Contains(Id(i)) && !NeedMoreThanADocument.Contains(Id(i)) && !IsUsable(i))
                .Select(Describe)
                .ToList();
            stillDisabled.Should().BeEmpty("a document is open");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(pdf);
        }
    }

    /// <summary>
    /// The declared leaf items of the menu bar. The Recent Files and Window lists are built from
    /// view-model entries and are covered by <c>MenuEntryTemplateTests</c>.
    /// </summary>
    private static List<MenuItem> LeafItems(Window window) =>
        window.FindControl<Menu>("MainMenuBar")!
            .GetLogicalDescendants().OfType<MenuItem>()
            .Where(m => !m.Items.OfType<MenuItem>().Any() && m.ItemsSource == null)
            .ToList();

    private static string Id(MenuItem item) =>
        CommandAccessibility.GetCommandId(item)
        ?? throw new InvalidOperationException($"menu item '{item.Header}' has no command id");

    /// <summary>
    /// What a user can reach: the item and every submenu above it enabled, and its command
    /// willing to run.
    /// </summary>
    private static bool IsUsable(MenuItem item)
    {
        for (ILogical? node = item; node is not null and not Menu; node = node.LogicalParent)
        {
            if (node is MenuItem menuItem && !menuItem.IsEnabled)
                return false;
        }
        return item.Command?.CanExecute(item.CommandParameter) ?? true;
    }

    private static string Describe(MenuItem item) => $"{item.Header} ({Id(item)})";
}
