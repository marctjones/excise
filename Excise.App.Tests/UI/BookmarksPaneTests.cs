using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Services.Input;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The reader's own bookmarks (#2379), through the window's view-model.</summary>
[Collection("AvaloniaTests")]
public sealed class BookmarksPaneTests : IDisposable
{
    private readonly ShownWindowTracker _windows = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-bookmarks-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        File.Delete(AppPaths.BookmarksPath);
        File.Delete(AppPaths.BookmarksPath + ".damaged");
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    private string Pdf(string name = "book.pdf", int pages = 5)
    {
        var path = Path.Combine(_tempDir, name);
        TestPdfGenerator.CreateMultiPagePdf(path, pages);
        return path;
    }

    private static async Task<MainWindowViewModel> OpenAsync(string path)
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        await vm.LoadDocumentAsync(path);
        return vm;
    }

    private static async Task BookmarkAsync(MainWindowViewModel vm, int page, string name = "")
    {
        vm.CurrentPageIndex = page - 1;
        await vm.BookmarksPane.ToggleCurrentPageCommand.Execute();
        if (name.Length > 0)
            Rename(vm, page, name);
    }

    private static void Rename(MainWindowViewModel vm, int page, string name)
    {
        var row = vm.BookmarksPane.Rows.Single(r => r.PageNumber == page);
        vm.BookmarksPane.Selected = row;
        vm.BookmarksPane.RenameCommand.Execute().Subscribe();
        row.IsRenaming.Should().BeTrue();
        row.EditedName = name;
        vm.BookmarksPane.CommitRename(row);
    }

    private static IEnumerable<(int, string)> Rows(MainWindowViewModel vm) =>
        vm.BookmarksPane.Rows.Select(r => (r.PageNumber, r.Heading));

    private static IEnumerable<(int, string)> Stored(string path) =>
        new BookmarkStore(NullLogger<BookmarkStore>.Instance).Load(path).Select(b => (b.Page, b.Name));

    [FixedAvaloniaFact]
    public async Task Bookmarks_AreListedInPageOrder_AndComeBackWithTheFile_WhichIsNotChanged()
    {
        var path = Pdf();
        var bytes = File.ReadAllBytes(path);
        var vm = await OpenAsync(path);
        vm.BookmarksPane.HasBookmarks.Should().BeFalse();
        vm.Sidebar.IsSidebarPaneAvailable(SidebarPane.Bookmarks).Should().BeFalse("an empty pane is not offered");

        await BookmarkAsync(vm, 4, "Exhibit B");
        await BookmarkAsync(vm, 2);

        Rows(vm).Should().Equal((2, "Page 2"), (4, "Exhibit B"));
        vm.Sidebar.IsSidebarPaneAvailable(SidebarPane.Bookmarks).Should().BeTrue();
        vm.FileState.HasUnsavedChanges.Should().BeFalse("a bookmark is not an edit of the document");

        var again = await OpenAsync(path);
        Rows(again).Should().Equal((2, "Page 2"), (4, "Exhibit B"));
        File.ReadAllBytes(path).Should().Equal(bytes);

        await again.CloseDocumentCommand.Execute();
        again.BookmarksPane.HasBookmarks.Should().BeFalse("another document has its own");
        Stored(path).Should().Equal((2, ""), (4, "Exhibit B"));
    }

    [FixedAvaloniaFact]
    public async Task BookmarkThisPage_IsCheckedOnABookmarkedPage_AndRemovesItsBookmark()
    {
        var path = Pdf();
        var vm = await OpenAsync(path);
        await BookmarkAsync(vm, 3);
        vm.BookmarksPane.IsCurrentPageBookmarked.Should().BeTrue();
        vm.CurrentPageIndex = 0;
        vm.BookmarksPane.IsCurrentPageBookmarked.Should().BeFalse();
        vm.CurrentPageIndex = 2;

        await vm.BookmarksPane.ToggleCurrentPageCommand.Execute();

        vm.BookmarksPane.HasBookmarks.Should().BeFalse();
        Stored(path).Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task ChoosingABookmark_IsAJump_SoGoBackReturns()
    {
        var vm = await OpenAsync(Pdf());
        await BookmarkAsync(vm, 5);
        vm.CurrentPageIndex = 1;

        vm.BookmarksPane.Selected = vm.BookmarksPane.Rows[0];
        vm.CurrentPageIndex.Should().Be(4);
        await vm.Navigation.GoBackCommand.Execute();

        vm.CurrentPageIndex.Should().Be(1);
    }

    [FixedAvaloniaFact]
    public async Task ABlankName_GoesBackToThePageNumber()
    {
        var path = Pdf();
        var vm = await OpenAsync(path);
        await BookmarkAsync(vm, 2, "  Schedule  ");
        Rows(vm).Should().Equal((2, "Schedule"));

        Rename(vm, 2, "   ");

        Rows(vm).Should().Equal((2, "Page 2"));
        Stored(path).Should().Equal((2, ""));
    }

    [FixedAvaloniaFact]
    public async Task BookmarksFollowTheirPages_AndTheOldFileKeepsItsNumbersUntilASave()
    {
        var path = Pdf();
        var vm = await OpenAsync(path);
        await BookmarkAsync(vm, 1, "first");
        await BookmarkAsync(vm, 3, "third");

        await vm.PageOrganization.MovePageAsync(2, 0);
        Rows(vm).Should().Equal((1, "third"), (2, "first"));
        Stored(path).Should().Equal([(1, "first"), (3, "third")], "the file on disk still has the old order");

        var copy = Path.Combine(_tempDir, "copy.pdf");
        await vm.SaveFileAsAsync(copy);

        Stored(copy).Should().Equal((1, "third"), (2, "first"));
        Stored(path).Should().Equal((1, "first"), (3, "third"));

        // The save reopened the document: the bookmarks still follow their pages.
        await vm.PageOrganization.MovePageAsync(0, 4);
        Rows(vm).Should().Equal((1, "first"), (5, "third"));
    }

    [FixedAvaloniaFact]
    public async Task ARemovedPagesBookmark_ComesBackWithUndo()
    {
        var path = Pdf();
        var vm = await OpenAsync(path);
        await BookmarkAsync(vm, 2, "two");
        await BookmarkAsync(vm, 4, "four");
        vm.CurrentPageIndex = 1;

        await vm.PageOrganization.RemovePagesCommand.Execute();
        Rows(vm).Should().Equal((3, "four"));

        await vm.History.UndoCommand.Execute();
        (await UiWait.UntilAsync(() => vm.BookmarksPane.Rows.Count == 2)).Should().BeTrue();
        Rows(vm).Should().Equal((2, "two"), (4, "four"));

        // Everything undone: the pages match the file again, so a new bookmark is stored at once.
        await BookmarkAsync(vm, 5);
        Stored(path).Should().Equal((2, "two"), (4, "four"), (5, ""));
    }

    [FixedAvaloniaFact]
    public async Task StoredBookmarks_PastTheEndOfAShortenedFile_AreNotShown()
    {
        var path = Pdf();
        await BookmarkAsync(await OpenAsync(path), 5);
        TestPdfGenerator.CreateMultiPagePdf(path, 2);

        (await OpenAsync(path)).BookmarksPane.HasBookmarks.Should().BeFalse();
    }

    [FixedAvaloniaFact]
    public async Task ADamagedBookmarksFile_IsSetAside_AndTheDocumentOpens()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(AppPaths.BookmarksPath)!);
        File.WriteAllText(AppPaths.BookmarksPath, "{ not json");
        var path = Pdf();

        var vm = await OpenAsync(path);
        vm.TotalPages.Should().Be(5);
        await BookmarkAsync(vm, 2);

        Stored(path).Should().Equal((2, ""));
        File.ReadAllText(AppPaths.BookmarksPath + ".damaged").Should().Be("{ not json");
    }

    [Theory]
    [InlineData(KeyModifiers.Control, false, WindowShortcut.BookmarkPage)]
    [InlineData(KeyModifiers.Meta, true, WindowShortcut.BookmarkPage)]
    [InlineData(KeyModifiers.Control | KeyModifiers.Alt, false, WindowShortcut.None)]
    [InlineData(KeyModifiers.None, false, WindowShortcut.None)]
    internal void CtrlD_BookmarksThePage(KeyModifiers modifiers, bool mac, WindowShortcut expected) =>
        WindowShortcutResolver.Resolve(Key.D, modifiers, default, mac).Should().Be(expected);

    [FixedAvaloniaFact]
    public async Task InTheWindow_KeysRenameAndDeleteTheChosenRow()
    {
        var vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        var path = Pdf();
        await vm.LoadDocumentAsync(path);
        await BookmarkAsync(vm, 2);
        await BookmarkAsync(vm, 4);
        await vm.Sidebar.ToggleBookmarksCommand.Execute();
        var list = window.BookmarksPanel.BookmarksList;
        (await UiWait.UntilAsync(() => list.IsEffectivelyVisible && list.GetVisualDescendants().OfType<ListBoxItem>().Count() == 2, window))
            .Should().BeTrue();
        list.SelectedIndex = 1;
        vm.CurrentPageIndex.Should().Be(3);
        list.ContainerFromIndex(1)!.Focus();

        window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        TextBox? box = null;
        (await UiWait.UntilAsync(() => (box = list.GetVisualDescendants().OfType<TextBox>().FirstOrDefault(b => b.IsFocused)) != null, window))
            .Should().BeTrue("the name box takes the caret");
        window.KeyTextInput("Signature");
        box!.CaretIndex = 0;
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
        Rows(vm).Should().Equal([(2, "Page 2"), (4, "ignature")], "Delete edits the name while it is being typed");

        window.KeyPress(Key.F2, RawInputModifiers.None, PhysicalKey.F2, null);
        (await UiWait.UntilAsync(() => list.GetVisualDescendants().OfType<TextBox>().Any(b => b.IsFocused), window)).Should().BeTrue();
        window.KeyTextInput("other");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Rows(vm).Should().Equal([(2, "Page 2"), (4, "ignature")], "Escape keeps the old name");

        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Rows(vm).Should().Equal((2, "Page 2"));
        Stored(path).Should().Equal((2, ""));
    }
}
