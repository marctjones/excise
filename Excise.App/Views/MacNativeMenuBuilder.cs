using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Threading;
using Excise.App.ViewModels;
using Excise.Core.Automation;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows.Input;

namespace Excise.App.Views;

internal static class MacNativeMenuBuilder
{
    public static NativeMenu Create(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        var state = new MenuState(viewModel);
        return state.Create();
    }

    /// <summary>
    /// #1584: one session's menu-bar entries, detached from any menu so a
    /// window's single <see cref="NativeMenu"/> can show them. Avalonia.Native
    /// binds a window's native menu to the first managed menu it is given and
    /// throws if handed another, so a window never swaps menus: it swaps the
    /// top-level items of its one menu instead (<see cref="WindowNativeMenu"/>).
    /// </summary>
    public static SessionMenu CreateSession(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        var state = new MenuState(viewModel);
        var holder = state.Create();
        var items = holder.Items.ToArray();
        // Remove one at a time: Clear() raises Reset without the old items,
        // so NativeMenu would leave each item's Parent set and the window's
        // menu would refuse to adopt it.
        while (holder.Items.Count > 0)
            holder.Items.RemoveAt(holder.Items.Count - 1);
        return new SessionMenu(items, state.Refresh);
    }

    /// <summary>A session's top-level menu items and the refresh that keeps them current.</summary>
    internal sealed class SessionMenu(IReadOnlyList<NativeMenuItemBase> items, Action refresh)
    {
        public IReadOnlyList<NativeMenuItemBase> Items { get; } = items;

        public void Refresh() => refresh();
    }

    private sealed class MenuState
    {
        private readonly MainWindowViewModel _viewModel;
        private readonly List<NativeMenuItem> _documentItems = new();
        private readonly List<NativeMenuItem> _textSelectionItems = new();
        private readonly List<NativeMenuItem> _redactionItems = new();
        private readonly List<NativeMenuItem> _selectionOnlyItems = new();
        // #2454: the Annotate tools, a radio group keyed by ArmedAnnotationTool.
        private readonly List<(NativeMenuItem Item, string Tool)> _annotationToolItems = new();
        private readonly NativeMenuItem _saveItem;
        private readonly NativeMenuItem _undoItem;
        private readonly NativeMenuItem _redoItem;
        private readonly NativeMenuItem _recentFilesItem;
        private readonly NativeMenuItem _cutItem;
        private readonly NativeMenuItem _selectTextItem;
        private readonly NativeMenuItem _typewriterItem;
        private readonly NativeMenuItem _typewriterNextEditItem;
        private readonly NativeMenuItem _typewriterDiscardItem;
        private readonly NativeMenuItem _redactionModeItem;
        private readonly NativeMenuItem _sidebarItem;
        private readonly NativeMenuItem _continuousScrollItem;
        private readonly NativeMenuItem _twoPagesItem;
        private readonly NativeMenuItem _coverPageItem;
        private readonly NativeMenuItem _outlineItem;
        private readonly NativeMenuItem _thumbnailsItem;
        private readonly NativeMenuItem _attachmentsItem;
        private readonly NativeMenuItem _annotationToolbarItem;
        private readonly NativeMenuItem _formsToolbarItem;
        private readonly NativeMenuItem _annotationsItem;
        private readonly NativeMenuItem _commentAnnotationsItem;
        private readonly NativeMenuItem _fieldAndLinkAnnotationsItem;
        private readonly NativeMenuItem _highlightFormFieldsItem;
        private readonly NativeMenuItem _annotationAuditItem;
        private readonly NativeMenuItem _extractPagesItem;
        private readonly NativeMenuItem _movePagesEarlierItem;
        private NativeMenuItem _flattenFormItem = null!;
        private readonly NativeMenuItem _movePagesLaterItem;
        private readonly NativeMenuItem _removePagesItem;
        private readonly NativeMenuItem _revealHiddenTextItem;
        private readonly NativeMenuItem _extendedContentItem;
        private readonly NativeMenuItem _formAuthoringItem;
        private readonly NativeMenuItem _printItem;
        private readonly NativeMenuItem _enforceRestrictionsItem;
        private readonly NativeMenuItem _removeRestrictionsItem;
        private readonly NativeMenuItem _windowItem;
        private readonly List<NativeMenuItem> _tabActionItems = new();
        private readonly List<DocumentTabSwitchCommand> _documentTabCommands = new();
        private readonly int _windowFixedItemCount;
        private IReadOnlyList<string>? _recentFilesSnapshot;
        private string? _openDocumentsSnapshot;

        public MenuState(MainWindowViewModel viewModel)
        {
            _viewModel = viewModel;
            _saveItem = CommandItem("Save", _viewModel.SaveFileCommand, PdfCommandIds.Save);
            // #782: Cmd+Z / Cmd+Shift+Z app-wide undo/redo.
            _undoItem = CommandItem("Undo", _viewModel.UndoCommand, PdfCommandIds.Undo);
            _redoItem = CommandItem("Redo", _viewModel.RedoCommand, PdfCommandIds.Redo);
            _recentFilesItem = Submenu("Open Recent");
            // #1888: Cut belongs to the focused text box only; IsEnabled tracks
            // CanCutFocusedText the same way the in-window Edit menu does.
            _cutItem = CommandItem("Cut", _viewModel.CutFocusedTextCommand, PdfCommandIds.Cut);
            _selectTextItem = ToggleItem("Select Text Mode", _viewModel.ToggleTextSelectionModeCommand, PdfCommandIds.SelectTextMode);
            _typewriterItem = ToggleItem("Typewriter Mode", _viewModel.ToggleTypewriterModeCommand);
            // #780: keep the discard / next-pending-edit affordances reachable on
            // macOS's native menu, not just the in-window AXAML menu.
            _typewriterNextEditItem = CommandItem("Go to Next Pending Type-over Edit", _viewModel.GoToNextPendingTypewriterEditCommand);
            _typewriterDiscardItem = CommandItem("Discard Pending Type-over Edits", _viewModel.DiscardPendingTypewriterEditsCommand);
            _redactionModeItem = ToggleItem("Redaction Mode", _viewModel.ToggleRedactionModeCommand, PdfCommandIds.ToggleRedactionMode);
            _continuousScrollItem = CommandItem("Continuous Scroll", _viewModel.ToggleContinuousViewCommand, PdfCommandIds.ToggleContinuousView);
            _twoPagesItem = CommandItem("Two Pages", _viewModel.ToggleTwoPageViewCommand, PdfCommandIds.ToggleTwoPages);
            _coverPageItem = CommandItem("Show Cover Page Alone", _viewModel.ToggleCoverPageCommand, PdfCommandIds.ToggleCoverPage);
            // #2452: one sidebar; the pane items choose what it shows.
            _sidebarItem = ToggleItem("Sidebar", _viewModel.ToggleSidebarCommand, PdfCommandIds.ToggleSidebar);
            _thumbnailsItem = ToggleItem("Thumbnails", _viewModel.ToggleThumbnailsCommand, PdfCommandIds.ToggleThumbnails);
            _outlineItem = ToggleItem("Outline", _viewModel.ToggleOutlineCommand, PdfCommandIds.ToggleOutline);
            // #1563: the in-window menu is hidden on macOS, so the pane toggle
            // must exist here too or it is unreachable on the primary platform.
            _attachmentsItem = ToggleItem("Attachments", _viewModel.ToggleAttachmentsCommand);
            // #1789/#2410: same reason — the optional toolbar rows have no other entry point on macOS.
            _annotationToolbarItem = ToggleItem("Annotation", _viewModel.ToggleAnnotationToolbarCommand);
            _formsToolbarItem = ToggleItem("Forms", _viewModel.ToggleFormsToolbarCommand);
            _annotationsItem = ToggleItem("Show Annotations", _viewModel.ToggleAnnotationsCommand);
            _commentAnnotationsItem = ToggleItem("Show Comments", _viewModel.ToggleCommentAnnotationsCommand);
            _fieldAndLinkAnnotationsItem = ToggleItem("Show Form Fields and Links", _viewModel.ToggleFieldAndLinkAnnotationsCommand);
            _highlightFormFieldsItem = ToggleItem("Highlight Form Fields", _viewModel.ToggleFormFieldHighlightingCommand);
            _annotationAuditItem = ToggleItem("Reveal Hidden Annotations", _viewModel.ToggleAnnotationAuditModeCommand);
            // #2411: one item per page command; Refresh names what it acts on and enables it.
            _extractPagesItem = CommandItem("Extract Page...", _viewModel.ExtractPagesCommand);
            _movePagesEarlierItem = CommandItem("Move Page Earlier", _viewModel.MovePagesEarlierCommand);
            _movePagesLaterItem = CommandItem("Move Page Later", _viewModel.MovePagesLaterCommand);
            _removePagesItem = CommandItem("Remove Page", _viewModel.RemovePagesCommand);
            _revealHiddenTextItem = ToggleItem("Reveal Hidden Text", _viewModel.ToggleRevealHiddenTextCommand);
            // #2088: the in-window menu is hidden on macOS, so the extended view needs its own item.
            _extendedContentItem = ToggleItem("Show Extended Layer Content", _viewModel.ToggleExtendedContentViewCommand, PdfCommandIds.ToggleExtendedContent);
            // #1476: the main toolbar hides low-priority actions when narrow, so
            // each must be reachable from the menu. On macOS this native menu is
            // the only one (the in-window MainMenuBar is hidden).
            _formAuthoringItem = ToggleItem("Form Authoring Mode", _viewModel.ToggleFormAuthoringModeCommand);
            // #1545: enabled only when a document is open AND its /P flags allow
            // printing, so it is not a document item; Refresh sets it.
            _printItem = CommandItem("Print...", _viewModel.PrintCommand, PdfCommandIds.Print);
            // #2094: checkable so the override is visible; always enabled because it outlives the open document.
            _enforceRestrictionsItem = ToggleItem("Enforce Document Restrictions", _viewModel.ToggleEnforceDocumentRestrictionsCommand, PdfCommandIds.EnforceRestrictions);
            // #2086: enabled only when the open document's /P restricts something; Refresh sets it.
            _removeRestrictionsItem = CommandItem("Remove Restrictions...", _viewModel.RemoveRestrictionsCommand, PdfCommandIds.RemoveRestrictions);
            // #1598/#1552/#1553: this window's own document tabs, then macOS's
            // window-tab actions, then the open documents.
            //
            // ⚠️ The first two items are THE ONLY WAY Control-Tab reaches the
            // in-app tabs on macOS. MainWindow.OnTabSwitchKeyDown handles the
            // same gesture through a tunnelling KeyDown handler, which works on
            // Windows and Linux and never fires here: AppKit takes Control-Tab
            // as a key-view/key-equivalent keystroke, so Avalonia is not told
            // (#1598, measured with a real CGEvent). Avalonia maps Key.Tab to
            // the NSMenuItem key equivalent "\t" (KeyTransform.mm), and an
            // item's native validation asks its IsEnabled, which Avalonia keeps
            // in step with Command.CanExecute — hence the live CanExecute on
            // DocumentTabSwitchCommand rather than a flag set here.
            //
            // The macOS actions below them keep AppKit's own names with
            // "Window" added: they switch the NSWindow tab group (several excise
            // WINDOWS merged into one), which is a different thing from the
            // document tabs of one window, and two identically titled pairs in
            // one menu would be indistinguishable.
            _windowItem = Submenu("Window",
                DocumentTabItem("Show Previous Tab", -1, new KeyGesture(Key.Tab, KeyModifiers.Control | KeyModifiers.Shift)),
                DocumentTabItem("Show Next Tab", +1, new KeyGesture(Key.Tab, KeyModifiers.Control)),
                Separator(),
                TabActionItem("Show Previous Window Tab", Workspace.MacWindowTabbing.TabAction.SelectPreviousTab),
                TabActionItem("Show Next Window Tab", Workspace.MacWindowTabbing.TabAction.SelectNextTab),
                // ⚠️ #1615: these two are the APPKIT actions on the NSWindow tab
                // group, while the in-window AXAML menu's identically titled
                // items act on the in-app tabs. Left as they were deliberately:
                // which a macOS user should get is a product call.
                TabActionItem("Move Tab to New Window", Workspace.MacWindowTabbing.TabAction.MoveTabToNewWindow),
                TabActionItem("Merge All Windows", Workspace.MacWindowTabbing.TabAction.MergeAllWindows));
            // No "Show or Hide Tab Bar" (#1649): AppKit's toggleTabBar: acts on the NSWindow tab
            // bar, but excise draws its own in-window tab strip, so the item did nothing.
            // #1598: the document list after these is rebuilt on every change,
            // so the fixed prefix is counted once rather than derived from
            // _tabActionItems.Count (which stopped being the whole prefix the
            // moment the two items above were added).
            _windowFixedItemCount = _windowItem.Menu!.Items.Count;
        }

        public NativeMenu Create()
        {
            var menu = new NativeMenu();

            Add(menu,
                Submenu("File",
                    CommandItem("Open...", _viewModel.OpenFileCommand, PdfCommandIds.Open),
                    _recentFilesItem,
                    Separator(),
                    TrackDocumentItem(_saveItem),
                    TrackDocumentItem(CommandItem("Save As...", _viewModel.SaveAsCommand, PdfCommandIds.SaveAs)),
                    (_flattenFormItem = CommandItem("Save Flattened Form Copy...", _viewModel.SaveFlattenedFormCopyCommand)),
                    // #2321: File > Export, as in Preview.
                    TrackDocumentItem(Submenu("Export",
                        TrackDocumentItem(CommandItem("Current Page as Image...", _viewModel.ExportCurrentPageCommand, PdfCommandIds.ExportCurrentPage)),
                        TrackDocumentItem(CommandItem("All Pages as Images...", _viewModel.ExportPagesCommand)))),
                    Separator(),
                    // #2410: Print in File, as on every platform.
                    _printItem,
                    Separator(),
                    TrackDocumentItem(CommandItem("Close Document", _viewModel.CloseDocumentCommand, PdfCommandIds.CloseDocument))));

            Add(menu,
                Submenu("Edit",
                    _undoItem,
                    _redoItem,
                    Separator(),
                    _cutItem,
                    // #2456: the standard titles, so muscle memory and Services match.
                    TrackTextSelectionItem(CommandItem("Copy", _viewModel.CopyTextCommand, PdfCommandIds.CopyText)),
                    TrackDocumentItem(CommandItem("Select All", _viewModel.SelectAllTextCommand, PdfCommandIds.SelectAll)),
                    Separator(),
                    // #2456: Edit > Find, as in every Mac app, with Use Selection for Find on ⌘E.
                    Submenu("Find",
                        TrackDocumentItem(CommandItem("Find...", _viewModel.ShowSearchCommand, PdfCommandIds.SearchOpen)),
                        TrackDocumentItem(CommandItem("Find Next", _viewModel.FindNextCommand, PdfCommandIds.SearchNext)),
                        TrackDocumentItem(CommandItem("Find Previous", _viewModel.FindPreviousCommand, PdfCommandIds.SearchPrevious)),
                        TrackTextSelectionOnlyItem(CommandItem("Use Selection for Find", _viewModel.UseSelectionForFindCommand, PdfCommandIds.SearchUseSelection))),
                    Separator(),
                    TrackDocumentItem(_selectTextItem),
                    TrackDocumentItem(_typewriterItem),
                    TrackDocumentItem(_formAuthoringItem),
                    _typewriterNextEditItem,
                    _typewriterDiscardItem));

            // #2456: View follows Edit, as the Apple HIG orders the menu bar.
            Add(menu,
                Submenu("View",
                    TrackDocumentItem(CommandItem("Zoom In", _viewModel.ZoomInCommand, PdfCommandIds.ZoomIn)),
                    TrackDocumentItem(CommandItem("Zoom Out", _viewModel.ZoomOutCommand, PdfCommandIds.ZoomOut)),
                    TrackDocumentItem(CommandItem("Actual Size", _viewModel.ZoomActualSizeCommand, PdfCommandIds.ZoomActualSize)),
                    TrackDocumentItem(CommandItem("Fit Width", _viewModel.ZoomFitWidthCommand, PdfCommandIds.ZoomFitWidth)),
                    TrackDocumentItem(CommandItem("Fit Page", _viewModel.ZoomFitPageCommand, PdfCommandIds.ZoomFitPage)),
                    Separator(),
                    TrackDocumentItem(CommandItem("Go to Page...", _viewModel.FocusPageBoxCommand, PdfCommandIds.GoToPage)),
                    CommandItem("Go Back", _viewModel.GoBackCommand, PdfCommandIds.GoBack),
                    CommandItem("Go Forward", _viewModel.GoForwardCommand, PdfCommandIds.GoForward),
                    Separator(),
                    TrackDocumentItem(_continuousScrollItem),
                    TrackDocumentItem(_twoPagesItem),
                    TrackDocumentItem(_coverPageItem),
                    Separator(),
                    _sidebarItem,
                    _thumbnailsItem,
                    _outlineItem,
                    _attachmentsItem,
                    Separator(),
                    _annotationsItem,
                    _highlightFormFieldsItem,
                    Submenu("Annotation Types",
                        _commentAnnotationsItem,
                        _fieldAndLinkAnnotationsItem),
                    Separator(),
                    Submenu("Toolbars",
                        _annotationToolbarItem,
                        _formsToolbarItem)));

            // #2410: the same order as MainWindow.axaml's Annotate menu: the everyday tools,
            // then Stamp (common four, then More Stamps), then More Tools.
            Add(menu,
                Submenu("Annotate",
                    TrackDocumentItem(AnnotationToolItem("Highlight", _viewModel.ToggleHighlightModeCommand, "Markup.Highlight")),
                    TrackDocumentItem(AnnotationToolItem("Underline", _viewModel.ToggleUnderlineModeCommand, "Markup.Underline")),
                    TrackDocumentItem(AnnotationToolItem("Strikethrough", _viewModel.ToggleStrikeOutModeCommand, "Markup.StrikeOut")),
                    TrackDocumentItem(AnnotationToolItem("Sticky Note", _viewModel.ToggleStickyNoteToolCommand, "StickyNote")),
                    TrackDocumentItem(AnnotationToolItem("Text Box", _viewModel.ToggleFreeTextModeCommand, "Shape.FreeText")),
                    TrackDocumentItem(AnnotationToolItem("Draw (Ink)", _viewModel.ToggleFreehandModeCommand, "Path.Ink")),
                    TrackDocumentItem(AnnotationToolItem("Square", _viewModel.ToggleSquareModeCommand, "Shape.Square")),
                    TrackDocumentItem(AnnotationToolItem("Circle", _viewModel.ToggleCircleModeCommand, "Shape.Circle")),
                    TrackDocumentItem(AnnotationToolItem("Line", _viewModel.ToggleLineModeCommand, "Path.Line")),
                    TrackDocumentItem(AnnotationToolItem("Arrow", _viewModel.ToggleArrowModeCommand, "Path.Arrow")),
                    TrackDocumentItem(AnnotationToolItem("Image Stamp...", _viewModel.ToggleImageStampModeCommand, "Shape.ImageStamp")),
                    Separator(),
                    TrackDocumentItem(StampSubmenu()),
                    Separator(),
                    TrackDocumentItem(Submenu("More Tools",
                        TrackDocumentItem(AnnotationToolItem("Squiggly", _viewModel.ToggleSquigglyModeCommand, "Markup.Squiggly")),
                        TrackDocumentItem(AnnotationToolItem("Polygon", _viewModel.TogglePolygonModeCommand, "Path.Polygon")),
                        TrackDocumentItem(AnnotationToolItem("Polyline", _viewModel.TogglePolyLineModeCommand, "Path.PolyLine"))))));

            Add(menu,
                Submenu("Document",
                    TrackDocumentItem(CommandItem("Insert Pages...", _viewModel.InsertPagesCommand)),
                    _extractPagesItem,
                    Separator(),
                    _movePagesEarlierItem,
                    _movePagesLaterItem,
                    TrackDocumentItem(CommandItem("Rotate Left 90°", _viewModel.RotatePageLeftCommand, PdfCommandIds.RotateLeft)),
                    TrackDocumentItem(CommandItem("Rotate Right 90°", _viewModel.RotatePageRightCommand, PdfCommandIds.RotateRight)),
                    TrackDocumentItem(CommandItem("Rotate 180°", _viewModel.RotatePage180Command)),
                    Separator(),
                    _removePagesItem,
                    Separator(),
                    CommandItem("Combine Documents...", _viewModel.CombineDocumentsCommand),
                    TrackDocumentItem(CommandItem("Split Document...", _viewModel.SplitDocumentCommand)),
                    Separator(),
                    // #1448. Listed here deliberately, same reasoning as #1414
                    // below: on macOS the in-window menu bar is hidden
                    // (MainWindow.axaml.cs), so a command that exists only in
                    // MainWindow.axaml is unreachable on this project's
                    // primary platform.
                    TrackDocumentItem(CommandItem("Security...", _viewModel.SecurityCommand)),
                    _removeRestrictionsItem,
                    _enforceRestrictionsItem,
                    // #1414 / #1550. Same reasoning: the in-window menu is hidden on macOS.
                    TrackDocumentItem(CommandItem("Attachments", _viewModel.AttachmentsCommand)),
                    TrackDocumentItem(CommandItem("Bates Numbering...", _viewModel.BatesNumberingCommand)),
                    TrackDocumentItem(CommandItem("Reduce File Size...", _viewModel.ReduceFileSizeCommand))));

            Add(menu,
                Submenu("Redaction",
                    TrackDocumentItem(_redactionModeItem),
                    TrackRedactionItem(CommandItem("Apply Redaction", _viewModel.ApplyRedactionCommand, PdfCommandIds.ApplyRedaction))));

            Add(menu,
                Submenu("Tools",
                    TrackDocumentItem(CommandItem("Verify Digital Signatures...", _viewModel.VerifySignaturesCommand)),
                    // #1476: the Forms toolbar is optional, so the menu is its fallback.
                    TrackDocumentItem(CommandItem("Auto-detect Form Fields", _viewModel.AutoDetectFieldsCommand)),
                    Separator(),
                    // #2410: the forensic views together, at the bottom.
                    Submenu("Audit",
                        TrackDocumentItem(_revealHiddenTextItem),
                        _annotationAuditItem,
                        _extendedContentItem)));

            Add(menu, _windowItem);

            Add(menu,
                Submenu("Help",
                    CommandItem("Documentation", _viewModel.ShowDocumentationCommand, PdfCommandIds.Documentation),
                    CommandItem("Keyboard Shortcuts", _viewModel.ShowShortcutsCommand, PdfCommandIds.KeyboardShortcuts)));

            menu.NeedsUpdate += (_, _) => Refresh();
            // #1551: RecentFiles is one collection shared by every session, so
            // subscribing to it here would root this menu — and its view model —
            // for the life of the process. The view model relays collection
            // changes as RecentFileMenuItems and drops that subscription when
            // its session ends; the menu listens to the view model alone.
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            Refresh();
            return menu;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (ShouldRefreshFor(e.PropertyName))
                QueueRefresh();
        }

        private void QueueRefresh()
        {
            if (Dispatcher.UIThread.CheckAccess())
                Refresh();
            else
                Dispatcher.UIThread.Post(Refresh, DispatcherPriority.Background);
        }

        private static bool ShouldRefreshFor(string? propertyName) =>
            propertyName is null
            or nameof(MainWindowViewModel.SaveButtonText)
            or nameof(MainWindowViewModel.CanUndo)
            or nameof(MainWindowViewModel.CanRedo)
            or nameof(MainWindowViewModel.UndoMenuHeader)
            or nameof(MainWindowViewModel.RedoMenuHeader)
            or nameof(MainWindowViewModel.IsDocumentLoaded)
            or nameof(MainWindowViewModel.CanPrint)
            or nameof(MainWindowViewModel.CanRemoveRestrictions)
            or nameof(MainWindowViewModel.PageCommandTarget)
            or nameof(MainWindowViewModel.CanRemovePages)
            or nameof(MainWindowViewModel.CanMovePagesEarlier)
            or nameof(MainWindowViewModel.CanMovePagesLater)
            or nameof(MainWindowViewModel.HasFormFields)
            or nameof(MainWindowViewModel.CanCutFocusedText)
            or nameof(MainWindowViewModel.IsTypewriterMode)
            or nameof(MainWindowViewModel.IsTextSelectionMode)
            or nameof(MainWindowViewModel.ArmedAnnotationTool)
            or nameof(MainWindowViewModel.IsFormAuthoringMode)
            or nameof(MainWindowViewModel.HasPendingTypewriterEdits)
            or nameof(MainWindowViewModel.HasTextSelection)
            or nameof(MainWindowViewModel.IsRedactionMode)
            or nameof(MainWindowViewModel.IsContinuousView)
            or nameof(MainWindowViewModel.IsTwoPageView)
            or nameof(MainWindowViewModel.ShowCoverPageAlone)
            or nameof(MainWindowViewModel.IsOutlineSidebarVisible)
            or nameof(MainWindowViewModel.IsThumbnailsSidebarVisible)
            or nameof(MainWindowViewModel.IsAttachmentsSidebarVisible)
            or nameof(MainWindowViewModel.IsAnnotationToolbarVisible)
            or nameof(MainWindowViewModel.IsFormsToolbarVisible)
            or nameof(MainWindowViewModel.AreAnnotationsVisible)
            or nameof(MainWindowViewModel.AreCommentAnnotationsVisible)
            or nameof(MainWindowViewModel.AreFieldAndLinkAnnotationsVisible)
            or nameof(MainWindowViewModel.AreFormFieldsHighlighted)
            or nameof(MainWindowViewModel.IsAnnotationAuditModeEnabled)
            or nameof(MainWindowViewModel.IsSidebarOpen)
            or nameof(MainWindowViewModel.HasOutline)
            or nameof(MainWindowViewModel.HasAttachments)
            or nameof(MainWindowViewModel.RevealHiddenText)
            or nameof(MainWindowViewModel.EnforceDocumentRestrictions)
            or nameof(MainWindowViewModel.IsExtendedContentViewEnabled)
            or nameof(MainWindowViewModel.OpenDocuments)
            or nameof(MainWindowViewModel.RecentFiles)
            or nameof(MainWindowViewModel.RecentFileMenuItems);

        public void Refresh()
        {
            _saveItem.Header = _viewModel.SaveButtonText;
            _undoItem.Header = _viewModel.UndoMenuHeader.TrimStart('_');
            _undoItem.IsEnabled = _viewModel.CanUndo;
            _redoItem.Header = _viewModel.RedoMenuHeader.TrimStart('_');
            _redoItem.IsEnabled = _viewModel.CanRedo;

            var isDocumentLoaded = _viewModel.IsDocumentLoaded;
            foreach (var item in _documentItems)
                item.IsEnabled = isDocumentLoaded;
            _printItem.IsEnabled = _viewModel.CanPrint;
            _printItem.ToolTip = _viewModel.PrintDisabledReason;
            _removeRestrictionsItem.IsEnabled = _viewModel.CanRemoveRestrictions;
            _flattenFormItem.IsEnabled = _viewModel.HasFormFields;
            var target = _viewModel.PageCommandTarget;
            _extractPagesItem.Header = $"Extract {target}...";
            _extractPagesItem.IsEnabled = isDocumentLoaded;
            _movePagesEarlierItem.Header = $"Move {target} Earlier";
            _movePagesEarlierItem.IsEnabled = _viewModel.CanMovePagesEarlier;
            _movePagesLaterItem.Header = $"Move {target} Later";
            _movePagesLaterItem.IsEnabled = _viewModel.CanMovePagesLater;
            _removePagesItem.Header = $"Remove {target}";
            _removePagesItem.IsEnabled = _viewModel.CanRemovePages;
            foreach (var item in _textSelectionItems)
                item.IsEnabled = _viewModel.CanCopyText;
            _cutItem.IsEnabled = _viewModel.CanCutFocusedText;
            foreach (var item in _selectionOnlyItems)
                item.IsEnabled = _viewModel.HasTextSelection;
            foreach (var item in _redactionItems)
                item.IsEnabled = isDocumentLoaded && _viewModel.IsRedactionMode;
            _selectTextItem.IsChecked = _viewModel.IsTextSelectionMode;
            _typewriterItem.IsChecked = _viewModel.IsTypewriterMode;
            _formAuthoringItem.IsChecked = _viewModel.IsFormAuthoringMode;
            _typewriterNextEditItem.IsEnabled = isDocumentLoaded && _viewModel.HasPendingTypewriterEdits;
            _typewriterDiscardItem.IsEnabled = isDocumentLoaded && _viewModel.HasPendingTypewriterEdits;
            _redactionModeItem.IsChecked = _viewModel.IsRedactionMode;
            _continuousScrollItem.ToggleType = MenuItemToggleType.CheckBox;
            _continuousScrollItem.IsChecked = _viewModel.IsContinuousView;
            _twoPagesItem.ToggleType = MenuItemToggleType.CheckBox;
            _twoPagesItem.IsChecked = _viewModel.IsTwoPageView;
            _coverPageItem.ToggleType = MenuItemToggleType.CheckBox;
            _coverPageItem.IsChecked = _viewModel.ShowCoverPageAlone;
            _outlineItem.IsChecked = _viewModel.IsOutlineSidebarVisible;
            _thumbnailsItem.IsChecked = _viewModel.IsThumbnailsSidebarVisible;
            _attachmentsItem.IsChecked = _viewModel.IsAttachmentsSidebarVisible;
            var armedTool = _viewModel.ArmedAnnotationTool;
            foreach (var (item, tool) in _annotationToolItems)
                item.IsChecked = tool == armedTool;
            _outlineItem.IsEnabled = _viewModel.HasOutline;
            _attachmentsItem.IsEnabled = _viewModel.HasAttachments;
            _annotationToolbarItem.IsChecked = _viewModel.IsAnnotationToolbarVisible;
            _formsToolbarItem.IsChecked = _viewModel.IsFormsToolbarVisible;
            _annotationsItem.IsChecked = _viewModel.AreAnnotationsVisible;
            _commentAnnotationsItem.IsChecked = _viewModel.AreCommentAnnotationsVisible;
            _fieldAndLinkAnnotationsItem.IsChecked = _viewModel.AreFieldAndLinkAnnotationsVisible;
            _highlightFormFieldsItem.IsChecked = _viewModel.AreFormFieldsHighlighted;
            _annotationAuditItem.IsChecked = _viewModel.IsAnnotationAuditModeEnabled;
            _sidebarItem.IsChecked = _viewModel.IsSidebarOpen;
            _revealHiddenTextItem.IsChecked = _viewModel.RevealHiddenText;
            _enforceRestrictionsItem.IsChecked = _viewModel.EnforceDocumentRestrictions;
            _extendedContentItem.IsChecked = _viewModel.IsExtendedContentViewEnabled;

            RefreshRecentFiles();
            RefreshWindowMenu();
        }

        /// <summary>
        /// #1553: the Window menu's document list, rebuilt only when the list,
        /// a name or an unsaved marker changed.
        /// </summary>
        private void RefreshWindowMenu()
        {
            var documents = _viewModel.OpenDocuments;
            foreach (var item in _tabActionItems)
                item.IsEnabled = documents.Count > 1;
            // #1598: the tab-switch items take their enabled state from their
            // command, because that is what a native key equivalent is
            // validated against at the moment the key is pressed. Setting
            // IsEnabled here as well would fight Avalonia, which writes it from
            // Command.CanExecute on every CanExecuteChanged.
            foreach (var command in _documentTabCommands)
                command.RaiseCanExecuteChanged();

            var snapshot = string.Join('\n', documents.Select(d =>
                $"{d.Title}|{d.FilePath}|{d.IsCurrent}|{d.HasUnsavedChanges}"));
            if (snapshot == _openDocumentsSnapshot)
                return;
            _openDocumentsSnapshot = snapshot;

            var windowMenu = _windowItem.Menu ??= new NativeMenu();
            // The tab actions and their separators stay; the document entries
            // after them are replaced.
            var fixedCount = _windowFixedItemCount;
            while (windowMenu.Items.Count > fixedCount)
                windowMenu.Items.RemoveAt(windowMenu.Items.Count - 1);

            if (documents.Count == 0)
                return;

            Add(windowMenu, Separator());
            foreach (var document in documents)
            {
                Add(windowMenu, new NativeMenuItem(MainWindowViewModel.OpenDocumentMenuHeader(document))
                {
                    ToolTip = document.FilePath,
                    Command = _viewModel.ActivateOpenDocumentCommand,
                    CommandParameter = document,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = document.IsCurrent,
                });
            }
        }

        /// <summary>
        /// One of this window's in-app document tabs (#1598, #1554), with the
        /// key equivalent Safari uses. The command's CanExecute is live, so the
        /// item is enabled — and its key equivalent therefore active — exactly
        /// while the window has more than one tab.
        /// </summary>
        private NativeMenuItem DocumentTabItem(string header, int step, KeyGesture gesture)
        {
            var command = new DocumentTabSwitchCommand(_viewModel, step);
            _documentTabCommands.Add(command);
            return new NativeMenuItem(header) { Command = command, Gesture = gesture };
        }

        /// <summary>
        /// Show the next or previous document tab of the window showing this
        /// session (#1598). Not a <c>ReactiveCommand</c> on the view model
        /// because its enabled state is a property of the WINDOW, which the
        /// session does not own and can move between.
        /// </summary>
        private sealed class DocumentTabSwitchCommand(MainWindowViewModel viewModel, int step) : ICommand
        {
            public event System.EventHandler? CanExecuteChanged;

            public bool CanExecute(object? parameter) => viewModel.CanSwitchTabs;

            public void Execute(object? parameter) => viewModel.SwitchTab(step);

            public void RaiseCanExecuteChanged() =>
                CanExecuteChanged?.Invoke(this, System.EventArgs.Empty);
        }

        private NativeMenuItem TabActionItem(string header, Workspace.MacWindowTabbing.TabAction action)
        {
            var item = new NativeMenuItem(header) { Command = new TabActionCommand(action) };
            _tabActionItems.Add(item);
            return item;
        }

        /// <summary>
        /// An AppKit tab action as a command, so the native menu keeps its
        /// "every leaf has a command" contract (CommandBindingSweepTests).
        /// </summary>
        private sealed class TabActionCommand(Workspace.MacWindowTabbing.TabAction action) : ICommand
        {
            public event System.EventHandler? CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object? parameter) => true;

            public void Execute(object? parameter) =>
                Workspace.MacWindowTabbing.Perform(action, logger: null);
        }

        private void RefreshRecentFiles()
        {
            var recentMenu = _recentFilesItem.Menu ??= new NativeMenu();
            var snapshot = _viewModel.RecentFiles.ToArray();
            if (_recentFilesSnapshot != null
                && snapshot.SequenceEqual(_recentFilesSnapshot)
                && recentMenu.Items.Count > 0)
            {
                return;
            }

            recentMenu.Items.Clear();
            _recentFilesSnapshot = snapshot;

            if (snapshot.Length == 0)
            {
                Add(recentMenu, new NativeMenuItem("No Recent Files") { IsEnabled = false });
                return;
            }

            var labels = Excise.App.Services.RecentFilesList.MenuLabels(snapshot);
            for (var i = 0; i < snapshot.Length; i++)
            {
                var path = snapshot[i];
                Add(recentMenu, new NativeMenuItem(labels[i])
                {
                    ToolTip = path,
                    Command = _viewModel.LoadRecentFileCommand,
                    CommandParameter = path
                });
            }
        }

        private NativeMenuItem TrackDocumentItem(NativeMenuItem item)
        {
            _documentItems.Add(item);
            return item;
        }

        private NativeMenuItem TrackTextSelectionItem(NativeMenuItem item)
        {
            _textSelectionItems.Add(item);
            return item;
        }

        // #2456: enabled by a selection alone, not by Copy's page-text fallback.
        private NativeMenuItem TrackTextSelectionOnlyItem(NativeMenuItem item)
        {
            _selectionOnlyItems.Add(item);
            return item;
        }

        private NativeMenuItem AnnotationToolItem(string header, ICommand command, string tool)
        {
            var item = new NativeMenuItem(header)
            {
                ToggleType = MenuItemToggleType.Radio,
                Command = command,
            };
            _annotationToolItems.Add((item, tool));
            return item;
        }

        private NativeMenuItem TrackRedactionItem(NativeMenuItem item)
        {
            _redactionItems.Add(item);
            return item;
        }

        private static KeyGesture? GestureFor(string? commandId)
        {
            var shortcut = commandId is null ? null : Services.Input.CommandShortcutPolicy.GetChord(PdfCommandRegistry.Get(commandId), mac: true);
            // A bare digit parses as its numeric Key value ("0" is Key.None): name the key, D0.
            if (shortcut is [.., '+', >= '0' and <= '9'])
                shortcut = shortcut.Insert(shortcut.Length - 1, "D");
            // Brackets and the slash parse only by their key names.
            if (shortcut is [.., '+', '/'])
                shortcut = shortcut[..^1] + nameof(Key.OemQuestion);
            if (shortcut is [.., '+', '['])
                shortcut = shortcut[..^1] + nameof(Key.OemOpenBrackets);
            else if (shortcut is [.., '+', ']'])
                shortcut = shortcut[..^1] + nameof(Key.OemCloseBrackets);
            return shortcut is null ? null : KeyGesture.Parse(shortcut);
        }

        private static NativeMenuItem CommandItem(string header, ICommand? command, string? commandId = null) =>
            new(header)
            {
                Command = command,
                IsEnabled = command != null,
                Gesture = GestureFor(commandId),
            };

        /// <summary>
        /// #2410: Annotate &gt; Stamp. The four stamps office documents use most, then every
        /// other standard stamp ISO 32000-2 names under More Stamps, as in MainWindow.axaml.
        /// </summary>
        private NativeMenuItem StampSubmenu()
        {
            NativeMenuItem Stamp(string header, string name) =>
                TrackDocumentItem(ParameterItem(header, _viewModel.ToggleStampModeCommand, name));

            return Submenu("Stamp",
                Stamp("Approved", "Approved"),
                Stamp("Draft", "Draft"),
                Stamp("Confidential", "Confidential"),
                Stamp("Final", "Final"),
                Separator(),
                Submenu("More Stamps",
                    Stamp("Experimental", "Experimental"),
                    Stamp("Not Approved", "NotApproved"),
                    Stamp("As Is", "AsIs"),
                    Stamp("Expired", "Expired"),
                    Stamp("Not For Public Release", "NotForPublicRelease"),
                    Stamp("Sold", "Sold"),
                    Stamp("Departmental", "Departmental"),
                    Stamp("Top Secret", "TopSecret"),
                    Stamp("For Comment", "ForComment"),
                    Stamp("For Public Release", "ForPublicRelease"),
                    Stamp("Information Only", "InformationOnly")));
        }

        private static NativeMenuItem ParameterItem(string header, ICommand? command, object parameter) =>
            new(header)
            {
                Command = command,
                CommandParameter = parameter,
                IsEnabled = command != null,
            };

        private static NativeMenuItem ToggleItem(string header, ICommand command, string? commandId = null) =>
            new(header)
            {
                ToggleType = MenuItemToggleType.CheckBox,
                Command = command,
                Gesture = GestureFor(commandId),
            };

        private static NativeMenuItem Submenu(string header, params NativeMenuItem[] items)
        {
            var item = new NativeMenuItem(header)
            {
                Menu = new NativeMenu()
            };
            foreach (var child in items)
                Add(item.Menu, child);
            return item;
        }

        private static NativeMenuItem Separator() => new NativeMenuItemSeparator();

        private static void Add(NativeMenu menu, NativeMenuItem item) =>
            menu.Items.Add(item);
    }
}
