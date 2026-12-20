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
    public void ASave_PreparesInOrder_Writes_ThenCommitsEveryone()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, changes: true));
        var target = Path.Combine(_dir, "out.pdf");

        var outcome = saver.Save(target);

        outcome.Succeeded.Should().BeTrue();
        outcome.ChangedBeforeWrite.Should().BeTrue("a participant changed the document before the write");
        File.Exists(target).Should().BeTrue();
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.committed", "typed.committed");
        service.CloseDocument();
    }

    [Fact]
    public void AFailedWrite_TellsEveryPreparedParticipant_AndCommitsNone()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, changes: true));

        var outcome = saver.Save(Path.Combine(_dir, "no-such-folder", "out.pdf"));

        outcome.Succeeded.Should().BeFalse();
        outcome.Failure.Should().NotBeNull();
        outcome.NeedsRerender.Should().BeTrue("the typed participant drew into the pages before the write failed");
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.failed", "typed.failed");
        service.CloseDocument();
    }

    [Fact]
    public void AParticipantThatRefuses_StopsTheSaveBeforeAnythingIsWritten()
    {
        var (saver, service) = Create();
        saver.Register(new Participant("note", _calls));
        saver.Register(new Participant("typed", _calls, throwOnPrepare: true));
        var target = Path.Combine(_dir, "out.pdf");

        var outcome = saver.Save(target);

        outcome.Failure.Should().BeOfType<InvalidOperationException>();
        File.Exists(target).Should().BeFalse();
        _calls.Should().Equal("note.prepare", "typed.prepare", "note.failed");
        service.CloseDocument();
    }
}
