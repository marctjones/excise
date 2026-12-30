using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Themes.Fluent2;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Printing;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Avalonia.Controls;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Screenshot capture for the UX/icon audit (<c>scripts/run-ux-icon-audit.sh</c>).
/// The three .axaml source-text audits that used to sit beside it (vector icons in
/// the toolbar/menu, every PathIcon resource resolving, the toolbar CommandIds and
/// tooltips) moved to <c>scripts/check-shell-xaml.sh</c>, a t0 gate (#1773): they
/// read three files and need no headless Avalonia session.
///
/// <para><b>What the captures are.</b> Synthetic headless renders for visual review,
/// not packaged-app save/reopen evidence (#1971). Each window is rendered under the
/// app's real theme and styles — Fluent2Theme plus <c>Styles/Brushes.axaml</c>
/// and <c>Styles/Controls.axaml</c> — which the shared TestApp does not load, so a
/// capture shows what a user sees (#1996). A capture is taken only once its state
/// is observably ready (search finished with matches, the page drawn after a mode
/// switch), under a bounded deadline instead of a fixed delay (#1971).</para>
/// </summary>
[Collection("AvaloniaTests")]
public class VisualPolishAuditTests
{
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(20);

    [FixedAvaloniaFact]
    public async Task CoreWorkflowScreenshots_AreCapturedForUxIconAudit()
    {
        var output = GetAuditOutputDirectory();
        Directory.CreateDirectory(output);

        var pdfPath = Path.Combine(output, "ux-audit-sample.pdf");
        TestPdfGenerator.CreateMultiPagePdf(pdfPath, pageCount: 4);

        var captures = new List<object>();
        var resources = AddAppResources();

        try
        {
            var vm = MainWindowViewModelTestFactory.Create();
            var window = WithAppStyles(new MainWindow
            {
                DataContext = vm,
                Width = 1280,
                Height = 900,
            });
            window.Show();

            captures.Add(await CaptureWindow(window, output, "01-empty-open.png",
                "Empty/open state with vector document icon and Open File command."));

            await vm.LoadDocumentAsync(pdfPath);
            vm.CurrentPageIndex = 1;
            vm.Sidebar.IsThumbnailsSidebarVisible = true;
            vm.Sidebar.IsOutlineSidebarVisible = true;
            captures.Add(await CaptureWindow(window, output, "02-document-navigation-page-organization.png",
                "Document navigation, thumbnails, page organization controls, zoom, and rotate buttons.",
                () => PageIsDrawn(window)));

            vm.Search.IsSearchVisible = true;
            vm.Search.SearchText = "Page";
            captures.Add(await CaptureWindow(window, output, "03-search.png",
                "Search bar, result controls, and search results panel — after the search completed.",
                () => !vm.Search.IsSearching && vm.Search.SearchMatches.Count > 0 && PageIsDrawn(window)));

            vm.Search.IsSearchVisible = false;
            vm.IsRedactionMode = true;
            captures.Add(await CaptureWindow(window, output, "04-redaction.png",
                "Redaction mode, apply button, and pending-redaction sidebar area.",
                () => PageIsDrawn(window)));

            // #1476: a non-maximized width, so the audit sees the toolbar degrade
            // (labels dropped, then icons shrunk, then low-priority items hidden)
            // rather than scroll sideways or wrap.
            window.Width = 1024;
            captures.Add(await CaptureWindow(window, output, "04b-narrow-toolbar-1024.png",
                "Toolbar at 1024 px in redaction mode: one row, no horizontal scroll bar, degraded by priority, zoom visible (#1476).",
                () => PageIsDrawn(window)));
            window.Width = 1280;

            vm.IsRedactionMode = false;
            vm.IsFormAuthoringMode = true;
            captures.Add(await CaptureWindow(window, output, "05-forms.png",
                "Form authoring mode, field-type picker, auto-detect affordance — page redrawn after the mode switch.",
                () => vm.IsFormAuthoringMode && PageIsDrawn(window)));

            vm.IsFormAuthoringMode = false;
            vm.IsTypewriterMode = true;
            vm.SelectedText = "Page 2";
            vm.CurrentTextSelectionPageArea = Excise.Core.Document.PdfPageRect.ViewerDips(2, 20, 20, 150, 24, 120);
            captures.Add(await CaptureWindow(window, output, "06-typewriter-annotations.png",
                "Typewriter mode plus highlight and sticky-note annotation commands.",
                () => vm.IsTypewriterMode && PageIsDrawn(window)));

            // Dark appearance (#2002): chrome switches, pages stay as the PDF draws them.
            vm.IsTypewriterMode = false;
            window.RequestedThemeVariant = ThemeVariant.Dark;
            // Locally styled elements (the status-bar mode badge) restyle a dispatcher
            // pass after the variant flips; the page is already drawn, so readiness
            // alone would capture them half-switched.
            await KeyboardTestHelpers.FlushDispatcherAsync();
            captures.Add(await CaptureWindow(window, output, "14-dark-main-window.png",
                "Main window in the Dark appearance: chrome on the dark tokens, page unchanged.",
                () => window.ActualThemeVariant == ThemeVariant.Dark && PageIsDrawn(window)));

            // #2452: the one sidebar on a document that fills every pane: an outline (its
            // /PageMode opens on it) and two attachments, so the switcher shows.
            window.RequestedThemeVariant = ThemeVariant.Light;
            await vm.LoadDocumentAsync(QaFixturePdf.Write(Path.Combine(output, "ux-audit-qa.pdf")));
            captures.Add(await CaptureWindow(window, output, "02b-sidebar-outline.png",
                "One sidebar, opened on the Outline the file asks for; the switcher offers Thumbnails, Outline and Attachments.",
                () => vm.Sidebar.IsOutlineSidebarVisible && PageIsDrawn(window)));
            vm.Sidebar.SelectSidebarPane(SidebarPane.Attachments);
            captures.Add(await CaptureWindow(window, output, "02c-sidebar-attachments.png",
                "The same sidebar switched to Attachments.",
                () => vm.Sidebar.IsAttachmentsSidebarVisible && PageIsDrawn(window)));
            vm.CopyHistory.Record("The parties agree that this Agreement is governed by the laws of Virginia.", 1);
            vm.CopyHistory.Record("Exhibit B, section 4.2", 3);
            vm.Sidebar.SelectSidebarPane(SidebarPane.CopyHistory);
            captures.Add(await CaptureWindow(window, output, "02d-sidebar-copy-history.png",
                "The same sidebar switched to Copy History, which View > Sidebar Panes > Copy History turns on.",
                () => vm.Sidebar.IsCopyHistorySidebarVisible && PageIsDrawn(window)));

            window.Close();

            // Settings and dialogs (#1996): previously absent from the audit.
            await CaptureDialog(captures, output, new PreferencesWindow
            {
                DataContext = new PreferencesViewModel(),
                Width = 720,
                Height = 520,
            }, "07-preferences.png", "Preferences: cards, readable option labels, platform-ordered footer.");
            await CaptureDialog(captures, output, new SecurityDialog
            {
                DataContext = new SecurityDialogViewModel(
                    true, _ => true, (_, _) => Task.FromResult<string?>(null), () => Task.FromResult<string?>(null)),
            }, "08-security.png", "Document Security: password confirmation, Show passwords, footer order.");
            await CaptureDialog(captures, output, new BatesNumberingDialog { DataContext = new BatesNumberingDialogViewModel() },
                "10-bates.png", "Bates Numbering: label column, readable position names.");
            await CaptureDialog(captures, output, new PictureWatermarkDialog { DataContext = new PictureWatermarkDialogViewModel(3, [1, 2], 12) },
                "10-watermark.png", "Add Watermark: layer, opacity, size, pages.");
            await CaptureDialog(captures, output, new ReduceFileSizeDialog { DataContext = new ReduceFileSizeDialogViewModel() },
                "11-reduce-file-size.png", "Reduce File Size preset picker.");
            await CaptureDialog(captures, output, new LinuxPrintDialog
            {
                DataContext = new LinuxPrintDialogViewModel([new CupsPrintQueue("Office", "idle", true)], pageCount: 4),
            }, "12-linux-print.png", "Linux printer chooser.");
            await CaptureDialog(captures, output, new AboutWindow(), "13-about.png", "About.");
            // #2488, #2489, #2498: the Mac dialog-walk features.
            await CaptureDialog(captures, output, new InsertPagesDialog
            {
                DataContext = new InsertPagesDialogViewModel(["exhibits.pdf"], sourcePageCount: 12, currentPageNumber: 3)
                { PageRangeText = "2-4, 9" },
            }, "26-insert-pages.png", "Insert Pages: which source pages, and where they go.");
            await CaptureDialog(captures, output, new MovePagesDialog
            {
                DataContext = new MovePagesDialogViewModel([1, 2, 4], totalPages: 12) { PageNumberText = "9" },
            }, "34-move-pages.png", "Move Pages: the start, the end, or beside a page typed by number.");
            await CaptureDialog(captures, output, new CropPagesDialog
            {
                DataContext = new CropPagesDialogViewModel(pageNumber: 3, [1, 2, 3], totalPages: 12),
            }, "32-crop-pages.png", "Crop Pages: which pages, and that cropping hides rather than removes.");
            // #2487: Split on one sheet, with the file count before anything is written.
            await CaptureDialog(captures, output, new SplitDocumentDialog
            {
                DataContext = new SplitDocumentDialogViewModel("report.pdf", pageCount: 23, hasOutline: false) { PagesPerFile = 5 },
            }, "30-split.png", "Split Document: how to split, and how many files it makes.");
            // #2492: Apply Redactions with the uncommon matching options folded away.
            await CaptureDialog(captures, output, new ApplyRedactionsDialog
            {
                DataContext = new ApplyRedactionsDialogViewModel(new Excise.App.Models.RedactionPreferences(), pendingCount: 3),
            }, "31-apply-redactions.png", "Apply Redactions: common choices up front.");
            await CaptureDialog(captures, output, new CombineDocumentsDialog
            {
                DataContext = new CombineDocumentsDialogViewModel(
                    [Path.Combine(output, "Engagement letter.pdf"), Path.Combine(output, "Invoice March.pdf"), Path.Combine(output, "Receipts.pdf")],
                    () => Task.FromResult<IReadOnlyList<string>>([]),
                    Path.Combine(output, "contract.pdf"),
                    openDocumentHasUnsavedChanges: false),
            }, "27-combine.png", "Combine Documents: the files in order, before saving.");
            await CaptureDialog(captures, output, new DocumentPropertiesDialog
            {
                DataContext = new DocumentPropertiesDialogViewModel(
                    new DocumentDescription("Settlement Agreement", "J. Smith", "Smith v. Jones", "settlement, draft"),
                    [
                        new DocumentPropertyRow("Application", "Microsoft Word"),
                        new DocumentPropertyRow("PDF producer", "macOS Quartz PDFContext"),
                        new DocumentPropertyRow("Created", "3/14/2026 9:12 AM"),
                        new DocumentPropertyRow("Modified", "3/15/2026 4:40 PM"),
                        new DocumentPropertyRow("PDF version", "1.7"),
                        new DocumentPropertyRow("Pages", "14"),
                        new DocumentPropertyRow("Page size", "8.5 × 11 in (Letter)"),
                        new DocumentPropertyRow("File size", "412 KB"),
                        new DocumentPropertyRow("Security", "None"),
                    ],
                    canEdit: true),
            }, "28-document-properties.png", "Document Properties.");
            var darkPreferences = new PreferencesWindow
            {
                DataContext = new PreferencesViewModel(),
                Width = 720,
                Height = 520,
            };
            WithAppStyles(darkPreferences).RequestedThemeVariant = ThemeVariant.Dark;
            darkPreferences.Show();
            captures.Add(await CaptureWindow(darkPreferences, output, "15-dark-preferences.png",
                "Preferences in the Dark appearance."));
            darkPreferences.Close();

            var manifestPath = Path.Combine(output, "ux-icon-audit.json");
            await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(new
            {
                schemaVersion = 2,
                generatedUtc = DateTimeOffset.UtcNow,
                issue = 559,
                scope = "Synthetic headless captures under the app's real theme and styles; not packaged-app evidence (#1971, #1996).",
                captures,
            }, new JsonSerializerOptions { WriteIndented = true }));

            File.Exists(manifestPath).Should().BeTrue();
        }
        finally
        {
            Application.Current!.Resources.MergedDictionaries.Remove(resources);
            TestPdfGenerator.CleanupTestFile(pdfPath);
        }
    }

    /// <summary>
    /// The message boxes, prompts and confirmations <see cref="AvaloniaUserDialogService"/>
    /// builds in code, shown the real way (<c>ShowDialog</c> on an owner). They are the
    /// dialogs users meet most, and were missing from the audit.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task MessageDialogScreenshots_AreCapturedForUxIconAudit()
    {
        var output = GetAuditOutputDirectory();
        Directory.CreateDirectory(output);
        var resources = AddAppResources();
        // The service creates its windows itself, so the app styles go on the
        // application for the duration rather than on each window.
        var theme = new Fluent2Theme();
        var controls = new StyleInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") };
        var app = Application.Current!;
        var variant = app.RequestedThemeVariant;
        app.Styles.Add(theme);
        app.Styles.Add(controls);
        app.RequestedThemeVariant = ThemeVariant.Light;
        var owner = new Window { Width = 1000, Height = 800 };
        try
        {
            owner.Show();
            var service = new AvaloniaUserDialogService(
                NullLogger<AvaloniaUserDialogService>.Instance,
                new FakeWindowHost { MainWindowResolver = () => owner });

            await CaptureOwnedDialog(owner, output, "20-message.png", () => service.ShowMessageAsync(
                "Redaction Complete", "3 areas were redacted. The redacted copy was saved to report.redacted.pdf."));
            await CaptureOwnedDialog(owner, output, "21-prompt.png", () => service.PromptTextAsync(
                "Add Sticky Note", "Enter note text:", "Check this clause"));
            await CaptureOwnedDialog(owner, output, "22-password.png", () => service.PromptPasswordAsync(
                "Password Required", "contract.pdf is protected. Enter its password to open it."));
            await CaptureOwnedDialog(owner, output, "23-confirm.png", () => service.ShowConfirmAsync(
                "Remove Restrictions", "Save a copy with every permission allowed? The open document is not changed."));
            await CaptureOwnedDialog(owner, output, "24-choice.png", () => service.ChooseAsync(
                "Insert Pages", "Where should the pages go?", ["Before the current page", "After the current page", "At the end"], 1, "Insert"));
            await CaptureOwnedDialog(owner, output, "25-unsaved.png", () => service.ShowUnsavedChangesAsync(
                "Unsaved Changes", "Do you want to save the changes you made to contract.pdf?", "Save a Copy..."));

            // #2495: the Keyboard Shortcuts table, in the macOS notation.
            var shortcuts = new Window
            {
                Width = 520,
                SizeToContent = SizeToContent.Height,
                Content = new Border
                {
                    Padding = new Thickness(24),
                    Child = new Excise.App.Views.KeyboardShortcutsView
                    { DataContext = Excise.App.ViewModels.HelpActions.KeyboardShortcuts(mac: true) },
                },
            };
            shortcuts.Show();
            await WaitForUi();
            await CaptureWindow(shortcuts, output, "29-shortcuts.png", "29-shortcuts.png");
            shortcuts.Close();
        }
        finally
        {
            owner.Close();
            app.Styles.Remove(theme);
            app.Styles.Remove(controls);
            app.RequestedThemeVariant = variant;
            app.Resources.MergedDictionaries.Remove(resources);
        }
    }

    private static async Task CaptureOwnedDialog(Window owner, string output, string fileName, Func<Task> show)
    {
        var showing = show();
        await WaitForUi();
        var dialog = owner.OwnedWindows.Should().ContainSingle($"{fileName} should have opened one dialog").Subject;
        await CaptureWindow(dialog, output, fileName, fileName);
        dialog.Close();
        await showing;
    }

    /// <summary>
    /// The readiness check must be able to fail (#1971): an empty viewer — the state
    /// the old 05-forms capture recorded — is not a drawn page.
    /// </summary>
    [FixedAvaloniaFact]
    public async Task PageIsDrawn_RejectsAViewerWithNoPage()
    {
        var resources = AddAppResources();
        try
        {
            var window = WithAppStyles(new MainWindow
            {
                DataContext = MainWindowViewModelTestFactory.Create(),
                Width = 1280,
                Height = 900,
            });
            window.Show();
            await WaitForUi();

            PageIsDrawn(window).Should().BeFalse("no document is open, so no page ink can be on screen");
            window.Close();
        }
        finally
        {
            Application.Current!.Resources.MergedDictionaries.Remove(resources);
        }
    }

    private static ResourceInclude AddAppResources()
    {
        var resources = new ResourceInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Brushes.axaml") };
        Application.Current!.Resources.MergedDictionaries.Add(resources);
        return resources;
    }

    private static T WithAppStyles<T>(T window) where T : Window
    {
        window.RequestedThemeVariant = ThemeVariant.Light;
        // Mirror App.axaml's Fluent2Theme: the system accent, which a
        // headless host does not have, so the theme's default shows.
        window.Styles.Add(new Fluent2Theme());
        window.Styles.Add(new StyleInclude(new Uri("avares://Excise.App.Shared/"))
        { Source = new Uri("avares://Excise.App.Shared/Styles/Controls.axaml") });
        return window;
    }

    private static async Task CaptureDialog(List<object> captures, string output, Window dialog, string fileName, string description)
    {
        WithAppStyles(dialog).Show();
        captures.Add(await CaptureWindow(dialog, output, fileName, description));
        dialog.Close();
    }

    /// <summary>
    /// True once the viewer shows page ink: it is not loading and its surface has
    /// dark (text) pixels. An empty canvas, or a page not yet drawn, has none.
    /// </summary>
    private static bool PageIsDrawn(Window window) => PageInk(window) >= MinInkPixels;

    /// <summary>Dark pixels on the viewer surface; -1 while there is no viewer or it is loading.</summary>
    private static int PageInk(Window window)
    {
        var viewer = window.GetVisualDescendants().OfType<PdfViewerControl>().FirstOrDefault();
        if (viewer == null || viewer.IsLoading || viewer.Bounds.Width < 1 || viewer.Bounds.Height < 1)
            return -1;
        using var rt = new RenderTargetBitmap(new PixelSize((int)viewer.Bounds.Width, (int)viewer.Bounds.Height));
        rt.Render(viewer);
        using var ms = new MemoryStream();
        rt.Save(ms, PngBitmapEncoderOptions.Default);
        ms.Position = 0;
        using var bmp = SKBitmap.Decode(ms);
        if (bmp == null)
            return -1;
        var dark = 0;
        for (var y = 0; y < bmp.Height; y++)
            for (var x = 0; x < bmp.Width; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Alpha > 128 && c.Red + c.Green + c.Blue < 384)
                    dark++;
            }
        return dark;
    }

    // The same ink test as GuiExpectedEffectTests (RGB sum below 384). The fixture's
    // two text lines draw a few hundred such pixels even at 67 % zoom; the empty
    // grey viewer canvas (sum ~696) and a white page draw none.
    private const int MinInkPixels = 40;

    private static async Task<object> CaptureWindow(
        Window window, string output, string fileName, string description, Func<bool>? ready = null)
    {
        await WaitForUi();
        if (ready != null)
        {
            var deadline = DateTime.UtcNow + ReadyTimeout;
            while (!ready())
            {
                if (DateTime.UtcNow > deadline)
                {
                    // Keep the unready frame beside the others so the failure can be looked at.
                    var stale = Path.Combine(output, Path.GetFileNameWithoutExtension(fileName) + ".NOT-READY.png");
                    using (var rt = new RenderTargetBitmap(new PixelSize(Math.Max(1, (int)window.Bounds.Width), Math.Max(1, (int)window.Bounds.Height))))
                    {
                        rt.Render(window);
                        rt.Save(stale, PngBitmapEncoderOptions.Default);
                    }
                    throw new TimeoutException(
                        $"{fileName}: the captured state was not ready within {ReadyTimeout.TotalSeconds:0} s " +
                        $"(viewer ink {PageInk(window)} px, need {MinInkPixels}; -1 = no viewer or still loading); frame kept as {stale}.");
                }
                await Task.Delay(50);
                await WaitForUi();
            }
        }

        var width = Math.Max(1, (int)Math.Round(window.Bounds.Width > 0 ? window.Bounds.Width : window.Width));
        var height = Math.Max(1, (int)Math.Round(window.Bounds.Height > 0 ? window.Bounds.Height : window.Height));
        var path = Path.Combine(output, fileName);

        using var renderTarget = new RenderTargetBitmap(new PixelSize(width, height));
        renderTarget.Render(window);
        renderTarget.Save(path, PngBitmapEncoderOptions.Default);

        new FileInfo(path).Length.Should().BeGreaterThan(1024, $"{fileName} should be a real screenshot artifact");
        return new
        {
            file = path,
            description,
            width,
            height,
            readinessChecked = ready != null,
        };
    }

    private static async Task WaitForUi()
    {
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Dispatcher.UIThread.RunJobs();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
    }

    private static string GetAuditOutputDirectory()
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("EXCISE_UX_AUDIT_OUTPUT");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
            return Path.GetFullPath(fromEnvironment);

        return Path.Combine(AppContext.BaseDirectory, "UI", "test-output", "ux-icon-audit");
    }
}
