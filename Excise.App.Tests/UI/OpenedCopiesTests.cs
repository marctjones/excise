using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reactive.Linq;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.SingleView;
using Excise.App.Tests.Utilities;
using Excise.App.Tests.Utilities.Fakes;
using Excise.App.ViewModels;
using Excise.Core.Document;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.UI;

/// <summary>Opening and saving documents that have an address and no path, as Android's do (#2679).</summary>
[Collection("AvaloniaTests")]
public sealed class OpenedCopiesTests : IDisposable
{
    private const string Address = "content://files/document/a%2Fb";

    private readonly FakeDocuments _documents = new();
    private readonly OpenedCopies _copies;

    public OpenedCopiesTests()
    {
        _copies = new OpenedCopies(_documents, NullLogger<OpenedCopies>.Instance);
        var path = Path.GetTempFileName();
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount: 2);
        _documents.Contents[Address] = File.ReadAllBytes(path);
        File.Delete(path);
    }

    public void Dispose()
    {
        // The storage is shared by the whole test run.
        var folder = Path.Combine(Excise.App.Services.AppPaths.DataDir, "opened");
        if (Directory.Exists(folder))
            Directory.Delete(folder, recursive: true);
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task Save_PutsTheChangedDocumentBackWhereItCameFrom()
    {
        var viewModel = await OpenAndAddAPageAsync();

        await viewModel.SaveFileCommand.Execute();

        PagesAt(Address).Should().Be(3);
        viewModel.FileState.HasUnsavedChanges.Should().BeFalse();
        OpenedCopies.FindUnfinished().Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task ASaveCutShort_KeepsTheWholeDocument_AndTheNextStartHasItStillToSave()
    {
        var viewModel = await OpenAndAddAPageAsync();
        _documents.FailAfterOpening = true;

        await viewModel.SaveFileCommand.Execute();

        _documents.Contents[Address].Should().HaveCountLessThan(100, "the source was left cut short");
        viewModel.FileState.HasUnsavedChanges.Should().BeTrue("the change is not where the user keeps the document");

        // The app starts again, and the document can be written this time.
        _documents.FailAfterOpening = false;
        var unfinished = OpenedCopies.FindUnfinished().Should().ContainSingle().Subject;
        var copies = new OpenedCopies(_documents, NullLogger<OpenedCopies>.Instance);
        copies.Tidy(open: [], recent: []);
        (await copies.RefreshAsync(unfinished)).Should().BeTrue();
        var next = CreateViewModel(copies);
        await next.LoadDocumentAsync(unfinished);
        next.TotalPages.Should().Be(3);
        next.FileState.HasUnsavedChanges.Should().BeTrue();

        await next.SaveFileCommand.Execute();

        PagesAt(Address).Should().Be(3);
        next.FileState.HasUnsavedChanges.Should().BeFalse();
        OpenedCopies.FindUnfinished().Should().BeEmpty();
    }

    [FixedAvaloniaFact(Timeout = 30000)]
    public async Task AReadOnlyDocument_IsSavedAsANewOne_AfterSayingSo()
    {
        const string chosen = "content://files/document/new";
        _documents.ReadOnly.Add(Address);
        _documents.Contents[chosen] = [];
        var before = _documents.Contents[Address];
        var dialogs = new Answers();
        var picker = new RecordingFilePicker().WillSave(await _copies.NewForAsync(chosen));
        var viewModel = await OpenAndAddAPageAsync(dialogs, picker);

        await viewModel.SaveFileCommand.Execute();

        dialogs.Confirmed.Should().ContainSingle().Which.Should().Contain("can't change");
        picker.LastSaveRequest!.IsSaveAs.Should().BeTrue();
        PagesAt(chosen).Should().Be(3);
        _documents.Contents[Address].Should().BeSameAs(before);
        viewModel.FileState.HasUnsavedChanges.Should().BeFalse();
    }

    [Fact]
    public async Task ARecentFile_KeepsItsAddressButNotItsContents()
    {
        var recent = await _copies.CopyInAsync(Address);
        _documents.Contents["content://files/other"] = [1];
        var other = await _copies.CopyInAsync("content://files/other");
        _documents.Contents["content://files/newest"] = [2];
        await _copies.CopyInAsync("content://files/newest");

        _copies.Tidy(open: [], recent: [recent]);

        File.Exists(recent).Should().BeFalse("only documents in use are kept");
        OpenedCopies.CanReopen(recent).Should().BeTrue();
        OpenedCopies.CanReopen(other).Should().BeFalse();
        _documents.Forgotten.Should().Equal("content://files/other");

        (await _copies.RefreshAsync(recent)).Should().BeTrue();
        File.ReadAllBytes(recent).Should().Equal(_documents.Contents[Address]);
        (await _copies.CopyInAsync(Address)).Should().Be(recent, "the list shows a document once");
    }

    [Fact]
    public async Task ASaveThatNeverOpenedTheSource_LeavesNothingUnfinished()
    {
        var path = await _copies.CopyInAsync(Address);
        _documents.FailToOpen = true;

        await FluentActions.Awaiting(() => _copies.WriteBackAsync(path)).Should().ThrowAsync<IOException>();

        OpenedCopies.IsUnfinished(path).Should().BeFalse();
    }

    private async Task<MainWindowViewModel> OpenAndAddAPageAsync(
        Answers? dialogs = null, RecordingFilePicker? picker = null)
    {
        var viewModel = CreateViewModel(_copies, dialogs, picker);
        await viewModel.LoadDocumentAsync(await _copies.CopyInAsync(Address));
        viewModel.PdfCoreDocument!.Pages.AddBlank(612, 792);
        viewModel.FileState.PageEditsCount = 1;
        return viewModel;
    }

    private static MainWindowViewModel CreateViewModel(
        OpenedCopies copies, Answers? dialogs = null, RecordingFilePicker? picker = null)
    {
        var viewModel = MainWindowViewModelTestFactory.Create(
            dialogService: dialogs ?? new Answers(), filePicker: picker ?? new RecordingFilePicker());
        viewModel.WriteBack.Copies = copies;
        return viewModel;
    }

    private int PagesAt(string address)
    {
        using var document = PdfDocument.Open(new MemoryStream(_documents.Contents[address]));
        return document.PageCount;
    }

    private sealed class Answers : Excise.App.Services.IUserDialogService
    {
        public List<string> Confirmed { get; } = [];

        public Task ShowMessageAsync(string title, string message) => Task.CompletedTask;

        public Task<bool> ShowConfirmAsync(string title, string message)
        {
            Confirmed.Add(message);
            return Task.FromResult(true);
        }

        public Task<Excise.App.Services.SaveOverOriginalDecision> AskToReplaceOriginalAsync(string title, string message) =>
            Task.FromResult(Excise.App.Services.SaveOverOriginalDecision.Replace);
    }

    internal sealed class FakeDocuments : IContentDocuments
    {
        public Dictionary<string, byte[]> Contents { get; } = [];
        public HashSet<string> ReadOnly { get; } = [];
        public List<string> Forgotten { get; } = [];
        public bool FailToOpen { get; set; }
        public bool FailAfterOpening { get; set; }

        public string ShareFolder { get; } = Path.Combine(Path.GetTempPath(), "excise-shared-" + Guid.NewGuid().ToString("N"));
        public List<string> Shared { get; } = [];

        public void Share(string path) => Shared.Add(path);

        public string NameOf(string address) => address.Split('/').Last() is var name && Path.HasExtension(name) ? name : name + ".pdf";

        public bool CanWrite(string address) => !ReadOnly.Contains(address);

        public bool Keep(string address) => true;

        public void Forget(string address) => Forgotten.Add(address);

        public Stream OpenRead(string address) => new MemoryStream(Contents[address]);

        public void Write(string address, Stream content, Action opened)
        {
            if (FailToOpen)
                throw new UnauthorizedAccessException();
            opened();
            Contents[address] = [1, 2, 3];
            if (FailAfterOpening)
                throw new IOException("The card was taken out.");
            using var all = new MemoryStream();
            content.CopyTo(all);
            Contents[address] = all.ToArray();
        }

        public void DeleteIfEmpty(string address)
        {
            if (Contents[address].Length == 0)
                Contents.Remove(address);
        }
    }
}
