using System.Reactive.Linq;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.Core.Document;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Excise.ReferenceTools;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>The Comments pane (#2372) and the optional author name (#2509), through the window's view-model.</summary>
[Collection("AvaloniaTests")]
public sealed class CommentsPaneTests : IDisposable
{
    private static readonly PdfRectangle Box = new(72, 600, 200, 620);

    private readonly ShownWindowTracker _windows = new();
    private readonly FakeTextClipboard _clipboard = new();
    private readonly string _tempDir = Directory.CreateTempSubdirectory("excise-comments-").FullName;

    public void Dispose()
    {
        _windows.Dispose();
        try { Directory.Delete(_tempDir, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>Three pages: Ann's note with Bob's reply on page 1, an unsigned square on page 2, Cy's highlight on page 3.</summary>
    private string CommentedPdf()
    {
        var plain = Path.Combine(_tempDir, "plain.pdf");
        var path = Path.Combine(_tempDir, "commented.pdf");
        TestPdfGenerator.CreateMultiPagePdf(plain, pageCount: 3);
        using var document = PdfDocument.Open(plain);
        var note = document.AddTextAnnotation(1, Box, "Check the total", author: "Ann");
        document.AddReply(1, note, "Looks right", "Bob");
        document.AddSquareAnnotation(2, Box);
        document.AddHighlightAnnotation(3, Box, "Second look", author: "Cy");
        document.Save(path);
        return path;
    }

    private async Task<MainWindowViewModel> OpenAsync(string? path = null)
    {
        var vm = MainWindowViewModelTestFactory.Create(clipboard: _clipboard);
        await vm.LoadDocumentAsync(path ?? CommentedPdf());
        (await UiWait.UntilAsync(() => vm.CommentsPane.HasComments)).Should().BeTrue("the comments are read when a document opens");
        return vm;
    }

    private static CommentEntry Row(MainWindowViewModel vm, string text) => vm.CommentsPane.Rows.Single(r => r.Text == text);

    [FixedAvaloniaFact]
    public async Task Rows_ListCommentsInPageOrder_WithRepliesUnderTheirComment()
    {
        var vm = await OpenAsync();

        vm.CommentsPane.Rows.Select(r => (r.PageNumber, r.IsReply, r.Heading, r.Text)).Should().Equal(
            (1, false, "Ann", "Check the total"),
            (1, true, "Bob", "Looks right"),
            (2, false, "Square", ""),
            (3, false, "Cy", "Second look"));
        vm.CommentsPane.CountText.Should().Be("3", "a reply is not another comment");
    }

    [FixedAvaloniaTheory]
    [InlineData("ann", "Check the total,Looks right")]
    [InlineData("right", "Check the total,Looks right")]
    [InlineData("page 3", "Second look")]
    [InlineData("highlight", "Second look")]
    [InlineData("nothing here", "")]
    public async Task Filter_KeepsWholeThreadsThatMatch(string filter, string expected)
    {
        var vm = await OpenAsync();

        vm.CommentsPane.Filter = filter;

        string.Join(",", vm.CommentsPane.Rows.Select(r => r.Text)).Should().Be(expected);
        vm.CommentsPane.HasNoMatches.Should().Be(expected.Length == 0);
    }

    [FixedAvaloniaFact]
    public async Task NewestFirst_OrdersThreadsByTheirLatestDate()
    {
        var path = Path.Combine(_tempDir, "dated.pdf");
        using (var document = PdfDocument.Open(CommentedPdf()))
        {
            // Page 1's thread is old except for its reply; page 3 is in between; page 2 has no date.
            Date(document, 1, 0, "D:20200101000000Z");
            Date(document, 1, 1, "D:20260101000000Z");
            Date(document, 2, 0, null);
            Date(document, 3, 0, "D:20230101000000Z");
            document.Save(path);
        }
        var vm = await OpenAsync(path);

        await vm.CommentsPane.SortCommand.Execute(true);
        vm.CommentsPane.Rows.Select(r => r.PageNumber).Should().Equal(1, 1, 3, 2);

        await vm.CommentsPane.SortCommand.Execute(false);
        vm.CommentsPane.Rows.Select(r => r.PageNumber).Should().Equal(1, 1, 2, 3);

        static void Date(PdfDocument document, int page, int index, string? date)
        {
            var annots = (PdfArray)document.Resolve(document.GetPage(page).Dictionary["Annots"]);
            var dictionary = (PdfDictionary)document.Resolve(annots[index]);
            dictionary.Remove("CreationDate");
            dictionary.Remove("M");
            if (date != null) dictionary.SetString("M", date);
        }
    }

    [FixedAvaloniaFact]
    public async Task ChoosingARowInTheList_GoesToItsPage_AndMarksIt()
    {
        var vm = MainWindowViewModelTestFactory.Create(clipboard: _clipboard);
        var window = _windows.Show(new MainWindow { DataContext = vm, Width = 1280, Height = 900 });
        await vm.LoadDocumentAsync(CommentedPdf());
        (await UiWait.UntilAsync(() => vm.CommentsPane.HasComments, window)).Should().BeTrue();
        await vm.Sidebar.ToggleCommentsCommand.Execute();
        var list = window.CommentsPanel.CommentsList;
        (await UiWait.UntilAsync(() => list.IsEffectivelyVisible && list.GetVisualDescendants().OfType<ListBoxItem>().Count() == 4, window))
            .Should().BeTrue("the pane lists the four rows");
        PdfPageRect? revealed = null;
        vm.CommentsPane.RevealRequested += (_, area) => revealed = area;

        list.SelectedIndex = 3;

        (await UiWait.UntilAsync(() => vm.CurrentPageIndex == 2, window)).Should().BeTrue("the highlight is on page 3");
        revealed.Should().Be(vm.CommentsPane.Rows[3].Area);
        vm.MarkedCommentArea.Should().Be(revealed);

        await vm.Sidebar.ToggleCommentsCommand.Execute();
        vm.MarkedCommentArea.Should().BeNull("a closed pane marks nothing");
    }

    [FixedAvaloniaFact]
    public async Task Reply_IsWrittenUndoneAndRedone_AndKeepsTheCommentChosen()
    {
        var vm = await OpenAsync();
        var pane = vm.CommentsPane;
        pane.Selected = Row(vm, "Second look");
        pane.CanReply.Should().BeFalse("nothing is typed yet");
        pane.ReplyText = "  Agreed ";

        await pane.ReplyCommand.Execute();

        pane.Rows.Select(r => r.Text).Should().Equal("Check the total", "Looks right", "", "Second look", "Agreed");
        pane.ReplyText.Should().BeEmpty();
        pane.Selected.Should().BeSameAs(pane.Rows[3]);
        vm.FileState.HasUnsavedChanges.Should().BeTrue();

        await vm.History.UndoCommand.Execute();
        pane.Rows.Should().HaveCount(4);
        await vm.History.RedoCommand.Execute();
        pane.Rows.Should().HaveCount(5);
        pane.Rows[4].IsReply.Should().BeTrue();
    }

    [FixedAvaloniaFact]
    public async Task ChoosingAnotherComment_DropsAReplyTypedUnderTheFirst()
    {
        var vm = await OpenAsync();
        vm.CommentsPane.Selected = vm.CommentsPane.Rows[0];
        vm.CommentsPane.ReplyText = "for Ann";

        vm.CommentsPane.Selected = vm.CommentsPane.Rows[3];

        vm.CommentsPane.ReplyText.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task Status_IsShownOnTheComment_AndUndoTakesItBack()
    {
        var vm = await OpenAsync();
        vm.CommentsPane.Selected = Row(vm, "Check the total");

        await vm.CommentsPane.SetStateCommand.Execute(PdfReviewState.Accepted);

        vm.CommentsPane.Selected!.State.Should().Be(PdfReviewState.Accepted);
        vm.CommentsPane.Selected.DetailText.Should().StartWith("Accepted");
        vm.CommentsPane.Rows.Should().HaveCount(4, "a status is not a comment of its own");

        await vm.History.UndoCommand.Execute();
        Row(vm, "Check the total").State.Should().Be(PdfReviewState.None);
    }

    [FixedAvaloniaFact]
    public async Task Delete_TakesTheReplies_AndUndoBringsThemBack()
    {
        var vm = await OpenAsync();
        vm.CommentsPane.Selected = Row(vm, "Check the total");

        await vm.CommentsPane.DeleteCommand.Execute();
        vm.CommentsPane.Rows.Select(r => r.PageNumber).Should().Equal(2, 3);

        await vm.History.UndoCommand.Execute();
        vm.CommentsPane.Rows.Where(r => r.PageNumber == 1).Select(r => (r.IsReply, r.Text)).Should().BeEquivalentTo(
            new[] { (false, "Check the total"), (true, "Looks right") });
    }

    [FixedAvaloniaFact]
    public async Task CopyList_IsPlainTextOfTheRowsShown()
    {
        var vm = await OpenAsync();
        vm.CommentsPane.Filter = "ann";

        await vm.CommentsPane.CopyAllCommand.Execute();

        var lines = _clipboard.Text!.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        lines.Should().HaveCount(4);
        lines[0].Should().StartWith("Page 1: Ann (Note");
        lines[1].Should().Be("  Check the total");
        lines[2].Should().StartWith("    Bob (Reply");
        lines[3].Should().Be("      Looks right");
    }

    [FixedAvaloniaFact]
    public async Task ClosingTheDocument_EmptiesThePane()
    {
        var vm = await OpenAsync();
        vm.CommentsPane.Selected = vm.CommentsPane.Rows[0];
        vm.CommentsPane.Filter = "ann";

        await vm.CloseDocumentCommand.Execute();

        vm.CommentsPane.HasComments.Should().BeFalse();
        vm.CommentsPane.Rows.Should().BeEmpty();
        vm.CommentsPane.Selected.Should().BeNull();
        vm.CommentsPane.Filter.Should().BeEmpty();
    }

    /// <summary>#2509: the saved /T, read with qpdf. Without a name there is no /T at all.</summary>
    [FixedAvaloniaTheory]
    [InlineData("  Dana Reviewer ", "Dana Reviewer")]
    [InlineData("", null)]
    public async Task AuthorName_IsWrittenIntoNewComments_OnlyWhenOneIsSet(string setting, string? expected)
    {
        OracleTools.Require(QpdfReferenceTool.IsAvailable, "qpdf reads the saved author");
        var plain = Path.Combine(_tempDir, "plain.pdf");
        var saved = Path.Combine(_tempDir, "saved.pdf");
        TestPdfGenerator.CreateMultiPagePdf(plain, pageCount: 1);
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(plain);
        var workflow = new AnnotationWorkflowService(
            service, NullLogger<AnnotationWorkflowService>.Instance);
        var vm = MainWindowViewModelTestFactory.Create(documentService: service, annotationWorkflow: workflow);
        vm.CommentAuthorName.Should().BeEmpty("no name is filled in from the computer's user");

        vm.CommentAuthorName = setting;
        workflow.AddRect(new StickyNoteRequest(
            1, Box, "a note"));
        var note = PdfCommentInventory.Read(service.GetCurrentDocument()!).Comments.Single();
        workflow.AddReply(note.Locator, "a reply");
        workflow.SetReviewState(note.Locator, PdfReviewState.Accepted);
        service.GetCurrentDocument()!.Save(saved);

        var authors = QpdfReferenceTool.JsonKey(saved, "qpdf")!.Value[1].EnumerateObject()
            .Where(o => o.Value.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Object
                && v.TryGetProperty("/Subtype", out var s) && s.GetString() == "/Text")
            .Select(o => o.Value.GetProperty("value").TryGetProperty("/T", out var t) ? t.GetString()!["u:".Length..] : null)
            .ToList();
        authors.Should().HaveCount(3, "the note, its reply and its status").And.OnlyContain(a => a == expected);
    }
}
