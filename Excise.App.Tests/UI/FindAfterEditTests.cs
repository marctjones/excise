using System.Reactive.Linq;
using Avalonia.Threading;
using AwesomeAssertions;
using Excise.Annotations;
using Excise.App.ViewModels;
using Excise.App.Models;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Authoring.Editing;
using Excise.Core.Document;
using Excise.Forms;
using Excise.Objects.Primitives;
using Excise.TestSupport;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>
/// Find after an edit: a search that has read every page before the edit finds what the edit put in,
/// and no longer what it took out.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class FindAfterEditTests : IAsyncLifetime
{
    private static readonly PdfRectangle Icon = new(100, 400, 120, 420);

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-find-edit-{Guid.NewGuid():N}.pdf");
    private readonly MainWindowViewModel _vm = MainWindowViewModelTestFactory.Create(thumbnailPrewarmEnabled: false);

    public ValueTask InitializeAsync()
    {
        File.WriteAllBytes(_path, RawPdf.FromObjects([
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /DA (/Helv 12 Tf 0 g) /DR << /Font << /Helv 7 0 R >> >> >> >>",
            "<< /Type /Pages /Kids [3 0 R 8 0 R] /Count 2 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Annots [6 0 R] /Resources << /Font << /Helv 7 0 R >> >> >>",
            RawPdf.Stream("BT /Helv 12 Tf 72 600 Td (Contract) Tj ET"),
            "null",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /V (Alice) /DA (/Helv 12 Tf 0 g) /Rect [72 700 300 720] /P 3 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /Helv 7 0 R >> >> >>",
        ]));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _vm.CloseDocumentCommand.Execute();
        File.Delete(_path);
    }

    private async Task OpenAndSearchAsync()
    {
        await _vm.LoadDocumentAsync(_path);
        _vm.Search.IsSearchVisible = true;
        await CountAsync("zebra", 0, "nothing holds it yet");
        await _vm._textIndexSession.BuildCompletion;
        _vm.TextIndex!.IsReady.Should().BeTrue();
    }

    private async Task CountAsync(string text, int expected, string because)
    {
        (await FoundAsync(text)).Should().HaveCount(expected, because);
    }

    private async Task<IReadOnlyList<Models.SearchMatch>> FoundAsync(string text)
    {
        _vm.Search.SearchText = text;
        _vm.Search.FindNow();
        await SettledAsync();
        return _vm.Search.SearchMatches;
    }

    private async Task SettledAsync()
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        do
        {
            await Task.Delay(10);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        while (!_vm.Search.MatchesAreCurrent && DateTime.UtcNow < deadline);
        _vm.Search.MatchesAreCurrent.Should().BeTrue("the search ends");
    }

    private async Task WriteNoteAsync(string text)
    {
        await _vm.StickyNotes.PlaceStickyNoteAsync(1, Icon.Left, Icon.Top);
        _vm.StickyNotes.StickyNotePopup!.Text = text;
        await _vm.StickyNotes.CommitOpenStickyNotePopupAsync();
    }

    private void TypeInField(string value)
    {
        var field = _vm.PdfCoreDocument!.GetPage(1).GetFormFields().Single();
        var before = field.Value;
        field.Fill(value);
        _vm.FormFields.OnFormFieldEdited(field, field.Value, before);
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ANewNote_IsFound_AndNotAfterUndo()
    {
        await OpenAndSearchAsync();
        await WriteNoteAsync("a zebra");
        await CountAsync("zebra", 1, "the new note says it");
        await _vm.History.UndoCommand.Execute();
        await CountAsync("zebra", 0, "the note is gone");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AFieldsTypedValue_IsFound_AndTheOldOneIsNot()
    {
        await OpenAndSearchAsync();
        await CountAsync("Alice", 2, "the field holds it");
        TypeInField("zebra");
        await CountAsync("zebra", 2, "the field holds it now");
        await CountAsync("Alice", 0, "it was typed over");
        await _vm.History.UndoCommand.Execute();
        await CountAsync("Alice", 2, "undo put it back");
        await CountAsync("zebra", 0, "undo took it out");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task PageText_HasTheTypedValue()
    {
        await _vm.LoadDocumentAsync(_path);
        var page = _vm.PdfCoreDocument!.GetPage(1);
        var before = page.Text;
        TypeInField("zebra");
        page.Text.Should().Contain("zebra", before);
        string.Concat(page.Letters.Select(l => l.Value)).Should().Contain("zebra").And.NotContain("Alice");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AnEditedNote_AReply_ATextBox_AndBatesNumbers_AreFound()
    {
        await OpenAndSearchAsync();
        await WriteNoteAsync("a horse");
        await CountAsync("zebra", 0, "the note is about a horse");

        var note = _vm.PdfCoreDocument!.GetPage(1).GetAnnotations().Single(a => a.Subtype == PdfAnnotationSubtype.Text);
        _vm.StickyNotes.ReopenStickyNote(1, note.Rect);
        _vm.StickyNotes.StickyNotePopup!.Text = "a zebra";
        await _vm.StickyNotes.CommitOpenStickyNotePopupAsync();
        await CountAsync("zebra", 1, "the note was rewritten");
        await CountAsync("horse", 0, "it was typed over");

        _vm.CommentsPane.Selected = _vm.CommentsPane.Rows.First();
        _vm.CommentsPane.ReplyText = "striped";
        await _vm.CommentsPane.ReplyCommand.Execute();
        await CountAsync("striped", 1, "the reply says it");

        _vm.PdfCoreDocument.AddFreeTextAnnotation(2, new PdfRectangle(72, 300, 300, 340), "boxed");
        _vm.AnnotationEdits.MarkAnnotationEdited(2);
        (await FoundAsync("boxed")).Should().NotBeEmpty("the text box says it");

        _vm.Bates.ApplyBatesNumbering(new BatesOptions { Prefix = "CASE-", NumberOfDigits = 6 });
        await CountAsync("CASE-", 2, "both pages are numbered");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TextTypedOntoAPage_IsFoundBeforeItIsSaved_AndOnceAfter()
    {
        await OpenAndSearchAsync();
        _vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 300, 300, 330), 1);
        var box = _vm.Typewriter.TypewriterTextOperations.Single();
        await CountAsync("zebra", 0, "the box is empty");

        _vm.Typewriter.OnTypewriterTextEdited(box.Id, "a zebra", 1);
        _vm.Search.MatchesAreCurrent.Should().BeFalse("open results follow the typing");
        await SettledAsync();
        var match = _vm.Search.SearchMatches.Should().ContainSingle().Subject;
        (match.PageIndex, match.X, match.Y, match.Width, match.Height).Should().Be((0, 72, 300, 228, 30));
        match.Context.Should().Contain("a zebra");

        _vm.Typewriter.OnTypewriterTextBoundsChanged(box.Id, new PdfRectangle(72, 200, 300, 230), 2);
        await SettledAsync();
        _vm.Search.SearchMatches.Should().ContainSingle().Which.PageIndex.Should().Be(1, "the box moved");

        await _vm.History.UndoCommand.Execute();
        await _vm.History.UndoCommand.Execute();
        await SettledAsync();
        _vm.Search.SearchMatches.Should().BeEmpty("the text was undone");
        await _vm.History.RedoCommand.Execute();
        await SettledAsync();
        _vm.Search.SearchMatches.Should().ContainSingle();

        var copy = Path.ChangeExtension(_path, ".copy.pdf");
        try
        {
            await _vm.SaveFileAsAsync(copy);
            await SettledAsync();
            _vm.Typewriter.TypewriterTextOperations.Should().BeEmpty();
            _vm.Search.SearchMatches.Should().ContainSingle("it is on the page now, and only there");
            await _vm.CloseDocumentCommand.Execute();
        }
        finally
        {
            File.Delete(copy);
        }
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task TypedText_ComesInPageOrder_AndFollowsTheSearchOptions()
    {
        await OpenAndSearchAsync();
        _vm.Typewriter.OnTypewriterTextCreated(new PdfRectangle(72, 300, 300, 330), 1);
        _vm.Typewriter.OnTypewriterTextEdited(_vm.Typewriter.TypewriterTextOperations.Single().Id, "contracts", 1);

        (await FoundAsync("Contract")).Select(m => m.PageIndex).Should().Equal(0, 0, 1);
        _vm.Search.SearchCaseSensitive = true;
        await CountAsync("Contract", 2, "the typed word has a small letter");
        _vm.Search.SearchCaseSensitive = false;
        _vm.Search.SearchWholeWords = true;
        await CountAsync("Contract", 2, "the typed word is longer");
        _vm.Search.SearchWholeWords = false;
        _vm.Search.SearchUseRegex = true;
        await CountAsync("contracts$", 1, "a pattern reads it too");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task OpenResults_FollowAnEdit_AndTheReaderStaysOnThePage()
    {
        await OpenAndSearchAsync();
        await CountAsync("Contract", 2, "it is on both pages");
        _vm.Search.JumpToSearchMatch(_vm.Search.SearchMatches[1]);
        await SettledAsync();
        var current = _vm.Search.SearchMatches[1];
        var reveals = 0;
        _vm.Search.SearchMatchRevealRequested += (_, _) => reveals++;

        TypeInField("Contract");
        _vm.Search.MatchesAreCurrent.Should().BeFalse("the document is another one now");
        await SettledAsync();

        _vm.Search.SearchMatches.Should().HaveCount(4, "the field's value counts twice, as page text and as a form value");
        _vm.Search.SelectedSearchMatch!.PageIndex.Should().Be(1);
        _vm.Search.SelectedSearchMatch.Y.Should().Be(current.Y);
        _vm.CurrentPageIndex.Should().Be(1);
        reveals.Should().Be(0);
        _vm.OperationStatus.Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ATypedValue_ReadsOnlyItsPageAgain()
    {
        await OpenAndSearchAsync();
        var before = _vm.TextIndex!;
        var other = before.GetPage(1);

        TypeInField("zebra");

        var after = _vm.TextIndex!;
        after.Should().NotBeSameAs(before);
        after.IsPageIndexed(1).Should().BeTrue();
        after.GetPage(1).Should().BeSameAs(other);
        await _vm._textIndexSession.BuildCompletion;
        after.GetPageText(0).Should().Contain("zebra");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task ATypedValue_DrawsItsThumbnailAgain_AndKeepsNoPictureOfItOnDisk()
    {
        await _vm.LoadDocumentAsync(_path);
        await _vm.ThumbnailSession.EnsureLoadedAsync(0);
        await _vm.ThumbnailSession.EnsureLoadedAsync(1);
        var (first, second) = (_vm.PageThumbnails[0].ThumbnailImage, _vm.PageThumbnails[1].ThumbnailImage);
        first.Should().NotBeNull();
        var file = Path.Combine(_vm.ThumbnailSession.ThumbnailCacheDirForTests!, "p00000.webp");
        for (var i = 0; i < 200 && !File.Exists(file); i++)
            await Task.Delay(10);
        var onDisk = File.ReadAllBytes(file);

        TypeInField("zebra");
        _vm.PageThumbnails[0].ThumbnailImage.Should().BeSameAs(first, "the old picture stays until the new one is there");
        await _vm.ThumbnailSession.RedrawTask!;

        _vm.PageThumbnails[0].ThumbnailImage.Should().NotBeNull().And.NotBeSameAs(first);
        _vm.PageThumbnails[1].ThumbnailImage.Should().BeSameAs(second);
        await Task.Delay(100);
        File.ReadAllBytes(file).Should().Equal(onDisk, "the edit is not in the file");
    }

    [FixedAvaloniaFact(Timeout = 60000)]
    public async Task AThumbnailAskedForBeforeAnEdit_ShowsTheEdit()
    {
        await _vm.LoadDocumentAsync(_path);
        var renders = _vm.ThumbnailSession.ThumbnailRenderCountForTests;
        var loading = _vm.ThumbnailSession.EnsureLoadedAsync(0);
        TypeInField("zebra");
        await loading;
        _vm.PageThumbnails[0].ThumbnailImage.Should().NotBeNull();
        (_vm.ThumbnailSession.ThumbnailRenderCountForTests - renders).Should().Be(2, "the picture that was under way had the old page");
    }
}
