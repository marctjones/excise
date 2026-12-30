using System;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>#2540: the Copy History pane lists what was copied from the open document, in memory only.</summary>
[Collection("AvaloniaTests")]
public sealed class CopyHistoryPaneTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("excise-copy-history-").FullName;
    private readonly FakeTextClipboard _clipboard = new();

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private async Task<MainWindowViewModel> OpenAsync()
    {
        var vm = MainWindowViewModelTestFactory.Create(clipboard: _clipboard);
        await vm.LoadDocumentAsync(Pdf("three.pdf"));
        return vm;
    }

    private string Pdf(string name)
    {
        var path = Path.Combine(_dir, name);
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 3);
        return path;
    }

    [FixedAvaloniaFact]
    public async Task Copies_AreListedNewestFirst_WithTheirPage_AndARepeatMovesUp()
    {
        var vm = await OpenAsync();

        await vm.SetSelectedTextAndCopyAsync("first");
        vm.CurrentPageIndex = 1;
        await vm.SetSelectedTextAndCopyAsync("second");
        vm.CopyHistory.Entries.Select(e => (e.Text, e.PageNumber)).Should().Equal(("second", 2), ("first", 1));

        vm.CurrentPageIndex = 0;
        await vm.SetSelectedTextAndCopyAsync("first");
        vm.CopyHistory.Entries.Select(e => e.Text).Should().Equal("first", "second");
    }

    [FixedAvaloniaFact]
    public async Task CopyAgain_PutsTheSelectedTextBackOnTheClipboard_AndKeepsItsPage()
    {
        var vm = await OpenAsync();
        await vm.SetSelectedTextAndCopyAsync("first");
        await vm.SetSelectedTextAndCopyAsync("second");
        vm.CurrentPageIndex = 2;

        vm.CopyHistory.Selected = vm.CopyHistory.Entries[1];
        await vm.CopyHistory.CopyAgainCommand.Execute();

        _clipboard.Text.Should().Be("first");
        vm.CopyHistory.Entries.Select(e => (e.Text, e.PageNumber)).Should().Equal(("first", 1), ("second", 1));
        vm.CopyHistory.Selected.Should().BeSameAs(vm.CopyHistory.Entries[0]);
    }

    [FixedAvaloniaFact]
    public async Task OnlyTheLastTwentyAreKept_AndClearLeavesTheClipboardAlone()
    {
        var vm = await OpenAsync();
        for (var i = 1; i <= 21; i++)
            await vm.SetSelectedTextAndCopyAsync($"text {i}");

        vm.CopyHistory.Entries.Should().HaveCount(20);
        vm.CopyHistory.Entries[^1].Text.Should().Be("text 2");

        await vm.CopyHistory.ClearCommand.Execute();
        vm.CopyHistory.HasEntries.Should().BeFalse();
        _clipboard.Text.Should().Be("text 21");
    }

    [FixedAvaloniaFact]
    public async Task OpeningAnotherDocument_ClearsTheList()
    {
        var vm = await OpenAsync();
        await vm.SetSelectedTextAndCopyAsync("from the first file");

        await vm.LoadDocumentAsync(Pdf("other.pdf"));

        vm.CopyHistory.Entries.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public void ThePane_IsOffByDefault_AndRememberedOnceChosen()
    {
        var vm = MainWindowViewModelTestFactory.Create();
        vm.Sidebar.IsCopyHistoryOffered.Should().BeFalse();
        vm.Sidebar.IsCopyHistorySidebarVisible.Should().BeFalse();

        vm.Sidebar.ToggleCopyHistorySidebar();
        vm.Sidebar.IsCopyHistorySidebarVisible.Should().BeTrue();

        var next = MainWindowViewModelTestFactory.Create();
        next.Sidebar.ApplySidebarPreference(open: true, vm.Sidebar.ChosenSidebarPaneName);
        next.Sidebar.IsCopyHistorySidebarVisible.Should().BeTrue();
        next.Sidebar.HasSidebarPaneChoice.Should().BeTrue("the switcher leads back to Thumbnails");
    }

    [Fact]
    public void Preview_RevealsBidiControls_ButTheTextStaysExact()
    {
        const string copied = "report\u202Efdp.exe";
        var entry = new CopyHistoryEntry(copied, 1, DateTime.Now);

        entry.Text.Should().BeSameAs(copied);
        entry.PreviewText.Should().Be("report[U+202E]fdp.exe");
        entry.UnicodeNotice.Should().Be("Contains bidirectional formatting controls");
        new CopyHistoryEntry("العربية 世界", 1, DateTime.Now).HasUnicodeNotice.Should().BeFalse();
    }

    [Fact]
    public void Preview_DoesNotCutASurrogatePairInHalf()
    {
        var entry = new CopyHistoryEntry(new string('a', 199) + "😀 and more", 1, DateTime.Now);

        entry.PreviewText.Should().Be(new string('a', 199) + "…");
    }
}
