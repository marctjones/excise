using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

/// <summary>The write transaction behind Save and Save As (#2381), with recording participants.</summary>
public sealed class DocumentSaverTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-saver-{Guid.NewGuid():N}");
    private readonly List<string> _calls = [];

    public DocumentSaverTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class Participant(string name, List<string> calls, bool changes = false, bool throwOnPrepare = false) : ISaveParticipant
    {
        public bool PrepareForSave(PdfDocument document)
        {
            calls.Add($"{name}.prepare");
            if (throwOnPrepare)
                throw new InvalidOperationException($"{name} refused");
            return changes;
        }

        public void SaveCommitted() => calls.Add($"{name}.committed");

        public bool SaveFailed()
        {
            calls.Add($"{name}.failed");
            return changes;
        }
    }

    private (DocumentSaver Saver, PdfDocumentService Service) Create()
    {
        var source = Path.Combine(_dir, "source.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(source, "Body");
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);
        service.LoadDocument(source);
        return (new DocumentSaver(service, NullLogger.Instance), service);
    }

    [Fact]
    public async Task ASave_PreparesInOrder_Writes_ThenCommitsEveryone()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, changes: true));
        var target = Path.Combine(_dir, "out.pdf");

        var outcome = await saver.SaveAsync(target);

        outcome.Succeeded.Should().BeTrue();
        outcome.ChangedBeforeWrite.Should().BeTrue("a participant changed the document before the write");
        File.Exists(target).Should().BeTrue();
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.committed", "typed.committed");
        service.CloseDocument();
    }

    [Fact]
    public async Task AFailedWrite_TellsEveryPreparedParticipant_AndCommitsNone()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, changes: true));

        var outcome = await saver.SaveAsync(Path.Combine(_dir, "no-such-folder", "out.pdf"));

        outcome.Succeeded.Should().BeFalse();
        outcome.Failure.Should().NotBeNull();
        outcome.NeedsRerender.Should().BeTrue("the typed participant drew into the pages before the write failed");
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.failed", "typed.failed");
        service.CloseDocument();
    }

    [Fact]
    public async Task AParticipantThatRefuses_StopsTheSaveBeforeAnythingIsWritten()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, throwOnPrepare: true));
        var target = Path.Combine(_dir, "out.pdf");

        var outcome = await saver.SaveAsync(target);

        outcome.Failure.Should().BeOfType<InvalidOperationException>();
        File.Exists(target).Should().BeFalse();
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.failed");
        service.CloseDocument();
    }

    /// <summary>#2890: the write is beside the window, and an edit that gets in all the same must not be lost.</summary>
    [Fact]
    public async Task AnEditDuringTheWrite_KeepsTheDocumentOpenWithIt_AndTheNextSaveWritesIt()
    {
        var (saver, service) = Create();
        var document = service.GetCurrentDocument()!;
        saver.Register(new Participant("typed", _calls));
        var asked = 0;

        var outcome = await saver.SaveAsync(null, revision: () => (asked++, 0));

        outcome.Failure.Should().BeOfType<DocumentChangedDuringSaveException>();
        _calls.Should().Equal("typed.prepare", "typed.failed");
        service.GetCurrentDocument().Should().BeSameAs(document);
        service.ReadsCurrentFile.Should().BeFalse("the file is a newer one than the document was read from");

        service.InsertBlankPage(1, 0);
        (await saver.SaveAsync(null)).Failure.Should().BeNull("the first save's file is not another program's change");
        service.PageCount.Should().Be(2);
        service.CloseDocument();
    }
}
