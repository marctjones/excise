using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Avalonia.Controls;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using SkiaSharp;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// #695 Phase 2 — expected-effect registry. Phase 1
/// (<see cref="GuiClickSafetySweepTests"/>) proves clicks don't crash or blank
/// the app; it cannot tell "Zoom In correctly redrew the page" from "some button
/// accidentally opened a sidebar or blanked a region it had no business touching",
/// because it has no per-command notion of what SHOULD change.
///
/// This battery declares, per command, which region may change and which must NOT,
/// and verifies with STRUCTURAL asserts — page-surface ink and panel
/// effective-visibility — not raw-pixel goldens (cross-OS font/AA variance makes
/// byte-level baselines brittle, as the existing visual-baseline tests already show).
///
/// The window has one content region — the page surface (<c>PdfViewerControl</c>) —
/// and six independently toggle-able panels (Outline, Thumbnails, Clipboard,
/// Search, Attachments, and the #1789 annotation toolbar row), each
/// <c>IsVisible</c>-bound to a VM flag. The contract for every
/// command in <see cref="Registry"/>:
///
///   • the page surface keeps comparable ink (no command here may blank the page);
///   • the command's declared <c>Flips</c> panel toggles visibility;
///   • every OTHER panel's visibility is unchanged (the "wrong region changed" guard).
///
/// Run at devicePixelRatio 1 and 2 (headless defaults to 1.0).
///
/// #978 expanded this registry from 16 entries to 71 of the ~87 ReactiveCommands
/// on <see cref="MainWindowViewModel"/> — every command whose expected region
/// effect is declarable against a single freshly-loaded one-page document. The
/// remainder stay out, each with a reason recorded at its would-be entry point
/// in <see cref="Registry"/> rather than in this summary (so the reason travels
/// with the exclusion instead of going stale up here): commands that take a
/// non-<c>Unit</c> parameter (no value here to supply), lifecycle commands that
/// quit the process or deliberately blank the document, one command that shells
/// out to the OS, one whose effect depends on registry ORDER, and page-count-
/// mutating commands whose own guards make them no-ops on this registry's
/// one-page fixture. They remain covered by Phase 1's universal safety net
/// (<see cref="GuiClickSafetySweepTests"/>) and by their own dedicated workflow
/// tests.
///
/// #1001 took the last of those out of "silently absent": the three page-count/
/// order-mutating commands now have a real, non-vacuous Phase 2 battery of their
/// own —
/// <see cref="PageCountAndOrderCommands_MutateTheDocument_AndChangeOnlyTheirRegion"/>
/// — on a 3-page fixture, asserting the mutation HAPPENED as well as the region
/// contract. It could not live in <see cref="Registry"/>, which shares one
/// single-page Document across every entry in sequence.
/// </summary>
[Collection("AvaloniaTests")]
public class GuiExpectedEffectTests
{
    private readonly ITestOutputHelper _out;
    public GuiExpectedEffectTests(ITestOutputHelper o) { _out = o; }

    private enum Panel { Outline, Thumbnails, TaskPanel, Search, Attachments, AnnotationToolbar, FormsToolbar }

    /// <summary>A command and the one panel it is expected to toggle (null = pure
    /// page-surface command that must leave every panel alone).</summary>
    /// <remarks><paramref name="AlsoFlips"/>: a second region the command shows as part of the
    /// same job, such as the find bar's results list (#2452).</remarks>
    private sealed record Effect(string Command, Panel? Flips, Panel? AlsoFlips = null);

    private static readonly Effect[] Registry =
    {
        // Page-surface-only: must keep the page inked and touch no panel.
        new("ZoomInCommand", null),
        new("ZoomOutCommand", null),
        new("ZoomActualSizeCommand", null),
        new("ZoomFitWidthCommand", null),
        new("ZoomFitPageCommand", null),
        new("NextPageCommand", null),
        new("PreviousPageCommand", null),

        // Page-MUTATION commands (rotate). #846 — the "continuous view doesn't
        // repaint after a page mutation" exclusion this comment used to cite —
        // was closed 2026-07-29, and NOT on a repaint fix: it was closed after
        // confirming in the LIVE GUI that the headless 0-ink reading was a test
        // -harness artifact (the manual pump loop not driving the continuous
        // tile re-render after a Document swap), then fixing a real but
        // DIFFERENT bug (reading-view scroll-position instability on rotate/
        // remove/move). Once that landed, this suite's own experiment (adding
        // RotatePageLeftCommand here and running it) held on the FIRST try —
        // the page-ink assert passes at both dpr 1 and 2 — so the hole closes
        // for free. Rotate is included below.
        new("RotatePageLeftCommand", null),
        new("RotatePageRightCommand", null),
        new("RotatePage180Command", null),
        // RemovePages / MovePagesEarlier / MovePagesLater (#2411) are
        // NOT in THIS registry: it loads a ONE-page fixture (BuildDensePdf) and
        // shares that single Document instance across every entry executed in
        // sequence, so a command that actually changed page COUNT would leave a
        // corrupted/empty document for every later entry in the same run. Their
        // own guards (RemoveCurrentPageAsync / MoveCurrentPage{Earlier,Later}Async, which they
        // use with no pages selected)
        // make them no-ops on a 1-page document, so an entry here would pass
        // VACUOUSLY — CanExecute true, command runs, guard turns it into a
        // no-op before anything a broken repaint could be measured against.
        // #1001 closed that hole in a sibling battery below rather than here:
        // PageCountAndOrderCommands_MutateTheDocument_AndChangeOnlyTheirRegion
        // runs all three against a 3-page fixture, in an order where each
        // guard's precondition holds, and asserts the mutation HAPPENED
        // (page order / page count) alongside the region contract — so it
        // cannot go green on a guard-blocked no-op.
        // ⚠️ These two are NOT pure page-surface commands, and saying they were
        // only held because the right sidebar used to be open by default.
        // The task panel is one SLOT shared by search results and pending
        // redactions (#2452), and entering redaction mode is exactly when the
        // pending-marks pane has to appear: a reader who marks a redaction
        // must be able to see the mark they made.
        new("ToggleRedactionModeCommand", Panel.TaskPanel),
        new("ToggleTextSelectionModeCommand", Panel.TaskPanel),
        new("ToggleTypewriterModeCommand", null),
        new("ToggleFormAuthoringModeCommand", null),
        new("ToggleContinuousViewCommand", null),
        new("ToggleFreehandModeCommand", null),
        new("ToggleLineModeCommand", null),
        new("ToggleArrowModeCommand", null),
        new("TogglePolygonModeCommand", null),
        new("TogglePolyLineModeCommand", null),
        new("ToggleRevealHiddenTextCommand", null),

        // File-dialog-backed commands. Under the default headless VM (no DI
        // container, no stubbed StorageProvider/MainWindowResolver) their
        // dialog seam is a null service that returns "nothing picked" /
        // "not confirmed" without showing UI or blocking — the same fact
        // GuiClickSafetySweepTests (Phase 1) relies on to invoke all of these
        // without hanging. They therefore no-op: no document/page change, no
        // panel change.
        new("OpenFileCommand", null),
        new("SaveFileCommand", null),
        new("SaveAsCommand", null),
        new("InsertPagesCommand", null),
        new("ExtractPagesCommand", null),
        new("CombineDocumentsCommand", null),
        new("SplitDocumentCommand", null),
        new("ExportCurrentPageCommand", null),
        new("ExportPagesCommand", null),
        new("SaveFlattenedFormCopyCommand", null),
        new("SecurityCommand", null),
        // #1563: the fixture carries no attachments, so these no-op (and the
        // folder picker is inert headlessly).
        new("SaveSelectedAttachmentCommand", null),
        new("SaveAllAttachmentsCommand", null),
        new("RemoveAllAttachmentsCommand", null),
        new("PrintCommand", null),
        new("PrintToPdfCommand", null),
        new("VerifySignaturesCommand", null),
        new("ShowPreferencesCommand", null),
        new("AboutCommand", null),
        new("ShowShortcutsCommand", null),

        // Page-selection / redaction-list / typewriter-queue commands that are
        // no-ops on a freshly loaded document with an empty selection/pending
        // list — included so a command that stopped being a safe no-op (started
        // touching a panel, or blanking the page) would be caught here.
        new("ClearSelectedPagesCommand", null),
        new("ApplyRedactionCommand", null),
        new("ClearAllRedactionsCommand", null),
        new("ApplyAllRedactionsCommand", null),
        new("DiscardPendingTypewriterEditsCommand", null),
        new("GoToNextPendingTypewriterEditCommand", null),
        new("UndoCommand", null),
        new("RedoCommand", null),

        // Selection-driven annotation commands — no-ops with no active text
        // selection / pending drag rect on a freshly loaded document.
        new("AddHighlightAnnotationFromSelectionCommand", null),
        new("AddUnderlineAnnotationFromSelectionCommand", null),
        new("AddStrikeOutAnnotationFromSelectionCommand", null),
        new("AddSquigglyAnnotationFromSelectionCommand", null),
        new("AddSquareAnnotationFromDragCommand", null),
        new("AddCircleAnnotationFromDragCommand", null),
        new("AddFreeTextAnnotationFromDragCommand", null),
        new("AddImageStampAnnotationFromDragCommand", null),
        new("AddStickyNoteAnnotationCommand", null),

        new("CopyTextCommand", null),
        new("AutoDetectFieldsCommand", null),
        new("FindCommand", null),
        new("FindNextCommand", null),
        new("FindPreviousCommand", null),

        // Panel toggles: flip exactly their own panel, leave the page + other panels.
        // #2452: one sidebar. Toggling Thumbnails (the pane shown) hides it; the sidebar
        // toggle brings it back on Thumbnails. This fixture has no outline and no
        // attachments, so those two panes are not on offer and their commands do nothing.
        new("ToggleThumbnailsCommand", Panel.Thumbnails),
        new("ToggleSidebarCommand", Panel.Thumbnails),
        new("ToggleOutlineCommand", null),
        new("ToggleCommentsCommand", null), // nor comments (#2372)
        new("ToggleAttachmentsCommand", null),
        // #2540: Copy History takes the sidebar from Thumbnails.
        new("ToggleCopyHistoryCommand", Panel.Thumbnails),
        // The Assistant takes it from Copy History, so no panel listed here changes.
        new("ToggleAssistantCommand", null),
        // #2687: Hidden Content takes the sidebar from the Assistant, so no panel listed here changes.
        new("ReviewHiddenContentCommand", null),
        // The find bar brings its results list into the task panel (#2452: nothing else
        // held that panel open any more, so opening search now shows it).
        new("ToggleSearchCommand", Panel.Search, Panel.TaskPanel),
        // #1789: the optional annotation toolbar row is an in-window region
        // exactly like the panels above (a Border whose IsVisible is the VM
        // flag), so it fits this registry's model directly.
        new("ToggleAnnotationToolbarCommand", Panel.AnnotationToolbar),
        new("ToggleFormsToolbarCommand", Panel.FormsToolbar),

        // NOT in this registry, with a live reason each:
        //  - RemovePendingRedactionCommand (Guid), SetTypewriterColorCommand
        //    (string), AddStampAnnotationFromDragCommand (string), GoToPageCommand
        //    (int), JumpToOutlineCommand (OutlineNode), LoadRecentFileCommand
        //    (string), OpenExternalLinkCommand (string),
        //    ShowDangerousLinkRefusalCommand (string), JumpToSearchMatchCommand
        //    (SearchMatch): all take a non-Unit TParam. cmd.Execute(null) on a
        //    typed command is not the "click it" this registry models — the
        //    harness has no real Guid/string/int/OutlineNode/SearchMatch to
        //    supply, and passing null risks an invalid-cast throw unrelated to
        //    the region contract this file checks.
        //  - ExitCommand, CloseDocumentCommand: lifecycle commands that quit the
        //    process / deliberately clear the document. Excluded here for the
        //    same reason GuiClickSafetySweepTests.SkipCommands excludes them —
        //    ExitCommand cannot run inside a test process at all, and
        //    CloseDocumentCommand blanks the page BY DESIGN, which is exactly
        //    what this registry's ink-preserved contract exists to catch.
        //  - ShowDocumentationCommand: opens a window of its own and changes
        //    nothing in this one; UserGuideTests covers it.
        //  - CloseSearchCommand: unconditionally sets IsSearchVisible = false,
        //    so its Search-panel effect only manifests when Search is already
        //    open. Whether that holds depends on registry ORDER (which entry
        //    ran last), which is exactly the kind of fragile, reorder-breaks-it
        //    assumption this registry should not encode. Covered directly by
        //    KeyboardShortcutEffectTests and RedactionAndSearchCommandTests.
    };

    [FixedAvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public async Task EachCommand_ChangesOnlyItsDeclaredRegion(double dpr)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-effect-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BuildDensePdf());

        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        // 950 wide keeps the page area the width it had when an attachments pane sat on the
        // right (#2452 removed it): the ink check compares Fit Page with Fit Width, and a
        // wider viewer only adds empty margin around a fitted page.
        var window = new MainWindow { DataContext = vm, Width = 950, Height = 900 };
        window.Show();
        try
        {
            // Scale BEFORE the load: set after it, a first render already in flight at dpr 1 can
            // land with nothing re-rendering at the new scale, leaving the surface blank (seen in
            // ~1 run in 3 at dpr 2, hidden while the settle wait silently timed out).
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            viewer.RenderScalingOverride = dpr;
            await vm.LoadDocumentAsync(path);

            var panels = new Dictionary<Panel, Control>
            {
                [Panel.Outline] = window.FindControl<Control>("OutlinePanel")!,
                [Panel.Thumbnails] = window.FindControl<Control>("ThumbnailsPanel")!,
                [Panel.TaskPanel] = window.FindControl<Control>("TaskPanel")!,
                [Panel.Search] = window.FindControl<Control>("SearchTextBox")!,
                [Panel.Attachments] = window.FindControl<Control>("AttachmentsPanel")!,
                [Panel.AnnotationToolbar] = window.FindControl<Control>("AnnotationToolbarBorder")!,
                [Panel.FormsToolbar] = window.FindControl<Control>("FormsToolbarBorder")!,
            };
            panels.Values.Should().OnlyContain(c => c != null, "every tracked region control must exist by name");

            var nameToCommand = BuildCommandMap(vm);
            await CaptureWhenInkedAsync(window, viewer); // settle the initial render

            var failures = new List<string>();
            int checkedCount = 0;

            foreach (var effect in Registry)
            {
                if (!nameToCommand.TryGetValue(effect.Command, out var cmd))
                {
                    failures.Add($"{effect.Command}: no such command on the ViewModel (renamed?)");
                    continue;
                }
                if (!cmd.CanExecute(null))
                {
                    _out.WriteLine($"skip {effect.Command} (CanExecute=false at this point)");
                    continue;
                }

                double inkBefore = 0;
                var visBefore = new Dictionary<Panel, bool>();
                await Dispatcher_InvokeCapture(window, viewer, panels, ink => inkBefore = ink, visBefore, mustBeInked: true);

                await Dispatcher_Execute(window, viewer, cmd);

                double inkAfter = 0;
                var visAfter = new Dictionary<Panel, bool>();
                await Dispatcher_InvokeCapture(window, viewer, panels, ink => inkAfter = ink, visAfter, mustBeInked: false);

                checkedCount++;

                // 1. Page surface preserved.
                if (inkAfter < inkBefore * 0.4)
                    failures.Add($"{effect.Command}: page ink collapsed {inkBefore:P2}→{inkAfter:P2} (dpr={dpr}) — a command must not blank the page");

                // 2/3. Exactly the declared panel flipped; all others unchanged.
                foreach (var p in Enum.GetValues<Panel>())
                {
                    bool changed = visBefore[p] != visAfter[p];
                    if (effect.Flips == p || effect.AlsoFlips == p)
                    {
                        if (!changed)
                            failures.Add($"{effect.Command}: expected to toggle {p} visibility but it stayed {visAfter[p]} (dpr={dpr})");
                    }
                    else if (changed)
                    {
                        failures.Add($"{effect.Command}: changed {p} visibility {visBefore[p]}→{visAfter[p]} (dpr={dpr}) — it must only affect {(effect.Flips?.ToString() ?? "the page surface")}");
                    }
                }
            }

            _out.WriteLine($"Verified {checkedCount}/{Registry.Length} registry commands at dpr={dpr}");
            if (failures.Count > 0) _out.WriteLine("FAILURES:\n  " + string.Join("\n  ", failures));

            checkedCount.Should().BeGreaterThan(12, "most registry commands should be executable with a doc loaded");
            failures.Should().BeEmpty("every command must change only its declared region");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    /// <summary>
    /// #1001 — the three page-count/order-mutating commands, against a fixture
    /// where their own guards do NOT block them.
    ///
    /// The registry above cannot host these: it shares one Document across every
    /// entry, and its fixture has a single page, on which
    /// <c>RemoveCurrentPageAsync</c> (needs <c>TotalPages &gt; 1</c>) and
    /// <c>MoveCurrentPage{Earlier,Later}Async</c> (need the current index off the
    /// boundary) return before doing anything. An entry there would have reported
    /// "checked" while measuring a no-op.
    ///
    /// So this runs them in an order where each precondition holds — page 1 of 3
    /// moves later, comes back earlier, then is removed — and asserts BOTH halves:
    ///
    ///   • the mutation ACTUALLY HAPPENED (page order changed / page count
    ///     dropped). This is the anti-vacuity teeth: on a 1-page fixture these
    ///     assertions fail, which is what makes the region contract below mean
    ///     something.
    ///   • the region contract Phase 2 exists for: the page surface keeps
    ///     comparable ink, and no panel's visibility changed.
    /// </summary>
    [FixedAvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(2.0)]
    public async Task PageCountAndOrderCommands_MutateTheDocument_AndChangeOnlyTheirRegion(double dpr)
    {
        const int PageCount = 3;
        var path = Path.Combine(Path.GetTempPath(), $"excise-effect-multi-{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, BuildDenseMultiPagePdf(PageCount));

        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = new MainWindow { DataContext = vm, Width = 1200, Height = 900 };
        window.Show();
        try
        {
            // Scale BEFORE the load: set after it, a first render already in flight at dpr 1 can
            // land with nothing re-rendering at the new scale, leaving the surface blank (seen in
            // ~1 run in 3 at dpr 2, hidden while the settle wait silently timed out).
            var viewer = window.FindControl<PdfViewerControl>("PdfViewerControl")!;
            viewer.RenderScalingOverride = dpr;
            await vm.LoadDocumentAsync(path);

            var panels = new Dictionary<Panel, Control>
            {
                [Panel.Outline] = window.FindControl<Control>("OutlinePanel")!,
                [Panel.Thumbnails] = window.FindControl<Control>("ThumbnailsPanel")!,
                [Panel.TaskPanel] = window.FindControl<Control>("TaskPanel")!,
                [Panel.Search] = window.FindControl<Control>("SearchTextBox")!,
                [Panel.Attachments] = window.FindControl<Control>("AttachmentsPanel")!,
                [Panel.AnnotationToolbar] = window.FindControl<Control>("AnnotationToolbarBorder")!,
                [Panel.FormsToolbar] = window.FindControl<Control>("FormsToolbarBorder")!,
            };

            var nameToCommand = BuildCommandMap(vm);
            await CaptureWhenInkedAsync(window, viewer);

            vm.TotalPages.Should().Be(PageCount, "fixture sanity — the guards under test need more than one page");
            vm.CurrentPageIndex.Should().Be(0, "a freshly loaded document starts on page 1");
            PageOrderSignature(vm).Should().Be("1,2,3",
                "fixture sanity — page order must be READABLE, or the mutation assertions below "
                + "could not tell a real reorder from a page whose marker text we failed to extract");

            var failures = new List<string>();

            // Each step names the command and what MUST be observably different
            // afterwards. Ordered so no guard short-circuits: page 1 of 3 is not
            // at the last boundary (Later runs), is then at index 1 so not at the
            // first boundary (Earlier runs), and 3 > 1 (Remove runs).
            var steps = new (string Command, string Mutation)[]
            {
                ("MovePagesLaterCommand", "order"),
                ("MovePagesEarlierCommand", "order"),
                ("RemovePagesCommand", "count"),
            };

            foreach (var (commandName, mutation) in steps)
            {
                var cmd = nameToCommand[commandName];
                if (!cmd.CanExecute(null))
                {
                    failures.Add($"{commandName}: CanExecute=false — this battery exists to execute it, not to skip it");
                    continue;
                }

                var orderBefore = PageOrderSignature(vm);
                var countBefore = vm.TotalPages;
                double inkBefore = 0;
                var visBefore = new Dictionary<Panel, bool>();
                await Dispatcher_InvokeCapture(window, viewer, panels, ink => inkBefore = ink, visBefore, mustBeInked: true);

                await Dispatcher_Execute(window, viewer, cmd);

                var orderAfter = PageOrderSignature(vm);
                var countAfter = vm.TotalPages;
                double inkAfter = 0;
                var visAfter = new Dictionary<Panel, bool>();
                await Dispatcher_InvokeCapture(window, viewer, panels, ink => inkAfter = ink, visAfter, mustBeInked: false);

                // 0. ANTI-VACUITY: the guard did not turn this into a no-op.
                if (mutation == "order" && orderAfter == orderBefore)
                    failures.Add($"{commandName}: page order is unchanged ({orderBefore}) — the command's own guard no-opped it, so nothing below was exercised");
                if (mutation == "count" && countAfter >= countBefore)
                    failures.Add($"{commandName}: page count stayed at {countBefore} — the command's own guard no-opped it, so nothing below was exercised");

                // 1. Page surface preserved.
                if (inkAfter < inkBefore * 0.4)
                    failures.Add($"{commandName}: page ink collapsed {inkBefore:P2}→{inkAfter:P2} (dpr={dpr}) — a page mutation must not blank the page");

                // 2. No panel may move: none of these three declares a panel effect.
                foreach (var p in Enum.GetValues<Panel>())
                {
                    if (visBefore[p] != visAfter[p])
                        failures.Add($"{commandName}: changed {p} visibility {visBefore[p]}→{visAfter[p]} (dpr={dpr}) — it must only affect the page surface");
                }

                _out.WriteLine($"{commandName}: order {orderBefore}→{orderAfter}, pages {countBefore}→{countAfter}, ink {inkBefore:P2}→{inkAfter:P2}");
            }

            // The per-step list first: it carries the "the guard no-opped it"
            // diagnosis, and a whole-document assert that fired ahead of it
            // would report the symptom while hiding which step was vacuous.
            if (failures.Count > 0) _out.WriteLine("FAILURES:\n  " + string.Join("\n  ", failures));
            failures.Should().BeEmpty("each page mutation must really happen, and must change only the page surface");
            vm.TotalPages.Should().Be(PageCount - 1, "the remove step must have taken a page off the document");
        }
        finally
        {
            window.Close();
            TestPdfGenerator.CleanupTestFile(path);
        }
    }

    /// <summary>The document's page ORDER, read from the pages' own text ("PAGE n").
    /// A move command that its guard blocked leaves this identical, which is how the
    /// battery above refuses to pass vacuously.</summary>
    private static string PageOrderSignature(MainWindowViewModel vm)
    {
        var doc = vm.PdfCoreDocument;
        if (doc == null) return "<no document>";
        var marks = new List<string>();
        for (int i = 0; i < doc.PageCount; i++)
        {
            string text;
            try { text = doc.Pages[i].Text ?? string.Empty; }
            catch { text = string.Empty; }
            var m = System.Text.RegularExpressions.Regex.Match(text, @"PAGE\s+(\d+)");
            marks.Add(m.Success ? m.Groups[1].Value : "?");
        }
        return string.Join(",", marks);
    }

    // ── per-step helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// Executes <paramref name="cmd"/>, then pumps until the viewer reports
    /// quiescent (or a bounded number of pumps have run — some commands have no
    /// viewer-visible effect at all, so quiescence is never guaranteed to be the
    /// stopping condition). Checks BEFORE sleeping: most of the ~85 commands this
    /// runs against have no rendering effect and are already quiescent on the
    /// first check, so the old unconditional 4x40ms cost the full 160ms on every
    /// one of them regardless (#1771).
    /// </summary>
    private static async Task Dispatcher_Execute(Window window, PdfViewerControl viewer, ICommand cmd)
    {
        cmd.Execute(null);
        // UntilAsync drains the dispatcher (RunJobs) before each check, so a command that flags
        // IsLoading via a POSTED job has set it by the time the condition is read (#1771).
        var settled = await UiWait.UntilAsync(
            () => !viewer.IsLoading && viewer.ContinuousPart.ContinuousInFlightCount == 0,
            window, TimeSpan.FromSeconds(20));
        settled.Should().BeTrue("the viewer must finish loading/rendering after a command executes");
    }

    /// <summary>Capture the page-surface ink (settled) and each panel's effective
    /// visibility in one settled sample. Waits for the viewer to finish loading
    /// (a page-mutating command such as rotate re-renders asynchronously) before
    /// sampling, so a mid-render blank frame is never mistaken for a blanked page.
    /// The wait is on the real condition, an inked frame, and fails loudly on timeout (#1771).</summary>
    private async Task Dispatcher_InvokeCapture(
        Window window, PdfViewerControl viewer, Dictionary<Panel, Control> panels,
        Action<double> setInk, Dictionary<Panel, bool> vis, bool mustBeInked)
    {
        double ink = 0;
        var settled = await UiWait.UntilAsync(() =>
        {
            if (viewer.IsLoading) return false;           // let the (re-)render finish
            using var bmp = Capture(viewer);
            ink = InkFraction(bmp);
            return ink > 0.002;                           // settled into an inked frame
        }, window, TimeSpan.FromSeconds(20));
        // The "after" sample may legitimately stay blank: the caller's ink-collapse check reports that.
        if (mustBeInked) settled.Should().BeTrue("the page surface must show ink once the viewer has settled");
        setInk(ink);
        foreach (var (p, c) in panels)
            vis[p] = c.IsEffectivelyVisible;
    }

    private static Dictionary<string, ICommand> BuildCommandMap(MainWindowViewModel vm)
    {
        var map = new Dictionary<string, ICommand>(StringComparer.Ordinal);
        foreach (var prop in vm.GetType().GetProperties())
        {
            if (!typeof(ICommand).IsAssignableFrom(prop.PropertyType)) continue;
            try { if (prop.GetValue(vm) is ICommand c) map[prop.Name] = c; }
            catch { /* skip */ }
        }
        return map;
    }

    // ── capture + ink (page surface) ────────────────────────────────────────────

    private static async Task<SKBitmap> CaptureWhenInkedAsync(Window window, PdfViewerControl viewer, int timeoutMs = 30000)
    {
        SKBitmap? last = null;
        var inked = await UiWait.UntilAsync(() =>
        {
            last?.Dispose();
            last = Capture(viewer);
            return InkFraction(last) > 0.002;
        }, window, TimeSpan.FromMilliseconds(timeoutMs));
        inked.Should().BeTrue("viewer produced no inked capture");
        return last!;
    }

    private static SKBitmap Capture(PdfViewerControl viewer)
    {
        var w = Math.Max(1, (int)viewer.Bounds.Width);
        var h = Math.Max(1, (int)viewer.Bounds.Height);
        using var rt = new RenderTargetBitmap(new PixelSize(w, h));
        rt.Render(viewer);
        using var ms = new MemoryStream();
        rt.Save(ms, PngBitmapEncoderOptions.Default);
        ms.Position = 0;
        return SKBitmap.Decode(ms) ?? throw new InvalidOperationException("Could not decode captured viewer surface.");
    }

    private const int ChromeMarginPx = 20;

    private static double InkFraction(SKBitmap bmp)
    {
        int count = 0;
        int right = bmp.Width - ChromeMarginPx;
        int bottom = bmp.Height - ChromeMarginPx;
        for (int y = 0; y < bottom; y++)
            for (int x = 0; x < right; x++)
            {
                var c = bmp.GetPixel(x, y);
                if (c.Alpha > 128 && c.Red + c.Green + c.Blue < 384) count++;
            }
        return (double)count / (bmp.Width * bmp.Height);
    }

    /// <summary>Multi-page fixture for the #1001 battery. Same dense body text as
    /// <see cref="BuildDensePdf"/> so the ink assertions behave identically, plus a
    /// per-page "PAGE n" marker that makes page ORDER observable — which is what
    /// distinguishes a real move from a guard-blocked no-op. Mirrors
    /// GuiClickSafetySweepTests' fixture of the same shape.</summary>
    private static byte[] BuildDenseMultiPagePdf(int pageCount)
    {
        var sb = new System.Text.StringBuilder();
        var offsets = new List<int>();
        void Obj(string s) { offsets.Add(sb.Length); sb.Append(s); }

        sb.Append("%PDF-1.7\n");

        // catalog(1) + pages(2) + two objects per page, THEN the font.
        //
        // ⚠️ `1 + 1 + pageCount * 2` — the arithmetic the sibling fixture in
        // GuiClickSafetySweepTests uses — is off by one: the last page's content
        // stream and the font claim the SAME object number (for pageCount=3 both
        // are object 8), so the final page loses its content and extracts as
        // empty. Measured here: the page-order signature read "1,2,?" until this
        // line was corrected, which would have quietly narrowed what the order
        // assertions below can observe.
        int fontObj = 3 + pageCount * 2;
        Obj("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        var kids = string.Join(" ", Enumerable.Range(0, pageCount).Select(i => $"{3 + i * 2} 0 R"));
        Obj($"2 0 obj\n<< /Type /Pages /Kids [{kids}] /Count {pageCount} >>\nendobj\n");

        for (int i = 0; i < pageCount; i++)
        {
            int pageId = 3 + i * 2;
            int contentId = pageId + 1;
            var content =
                $"BT /F1 20 Tf 60 740 Td (EXCISE EXPECTED EFFECT PAGE {i + 1} LINE ONE) Tj " +
                "0 -26 Td (THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG) Tj " +
                "0 -26 Td (0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ) Tj " +
                "0 -26 Td (FOURTH LINE OF BODY TEXT FOR INK MASS) Tj " +
                "0 -26 Td (FIFTH LINE KEEPS THE PAGE WELL INKED) Tj ET";
            Obj($"{pageId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
                $"/Resources << /Font << /F1 {fontObj} 0 R >> >> /Contents {contentId} 0 R >>\nendobj\n");
            Obj($"{contentId} 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        }

        Obj($"{fontObj} 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        int total = fontObj + 1;
        int xref = sb.Length;
        sb.Append($"xref\n0 {total}\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append($"trailer\n<< /Size {total} /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");

        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static byte[] BuildDensePdf()
    {
        var content =
            "BT /F1 20 Tf 60 740 Td (EXCISE EXPECTED EFFECT CHECK LINE ONE) Tj " +
            "0 -26 Td (THE QUICK BROWN FOX JUMPS OVER THE LAZY DOG) Tj " +
            "0 -26 Td (0123456789 ABCDEFGHIJKLMNOPQRSTUVWXYZ) Tj " +
            "0 -26 Td (FOURTH LINE OF BODY TEXT FOR INK MASS) Tj " +
            "0 -26 Td (FIFTH LINE KEEPS THE PAGE WELL INKED) Tj ET";

        var sb = new System.Text.StringBuilder();
        var offsets = new List<int>();
        void Obj(string s) { offsets.Add(sb.Length); sb.Append(s); }

        sb.Append("%PDF-1.7\n");
        Obj("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n");
        Obj("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] " +
            "/Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>\nendobj\n");
        Obj($"4 0 obj\n<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        Obj("5 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        int xref = sb.Length;
        sb.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
        sb.Append("trailer\n<< /Size 6 /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF");
        return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
    }
}
