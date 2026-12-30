using System.Collections.Concurrent;
using System.Text;
using AwesomeAssertions;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Objects.Primitives;
using Xunit;

namespace Excise.Core.Tests.Writing;

/// <summary>A PDF that is open while its pages are still being made.</summary>
public sealed class PdfFileInPartsTests : IDisposable
{
    /// <summary>More numbers than a part has objects, as when it is not known before.</summary>
    private const int NumbersPerPage = 4;

    private readonly string _path = Path.Combine(Path.GetTempPath(), $"excise-parts-{Guid.NewGuid():N}.pdf");
    private readonly ConcurrentQueue<int> _made = new();

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void A_page_is_made_when_it_is_read_and_only_once()
    {
        using var document = Open(pages: 5, workers: 0);
        _made.Should().Equal(0);

        ContentOf(document, 4).Should().Be("% page 4\n");
        ContentOf(document, 4).Should().Be("% page 4\n");
        document.GetPage(2).Width.Should().Be(102);

        _made.Should().Equal(0, 3);
        document.Parts!.Progress.Should().Be((2, 5));
    }

    [Fact]
    public async Task The_file_is_a_whole_PDF_once_every_page_is_made()
    {
        using var document = Open(pages: 120, workers: 3);
        await document.Parts!.Whole.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        using var again = PdfDocument.Open(_path);
        again.WasRepairedToOpen.Should().BeFalse();
        again.LoadWarnings.Should().BeEmpty();
        for (var page = 1; page <= 120; page++)
            ContentOf(again, page).Should().Be($"% page {page}\n");
        _made.Should().OnlyHaveUniqueItems().And.HaveCount(120);
        document.SourceFileState!.Value.HasChangedOnDisk().Should().BeFalse();
    }

    [Fact]
    public void Saving_early_saves_every_page_and_the_edits()
    {
        using var document = Open(pages: 60, workers: 0);
        document.GetPage(2).Dictionary.SetInt("Rotate", 90);
        document.AddIndirectObject(new PdfInteger(7)).ObjectNum.Should().BeGreaterThan(60 * (NumbersPerPage + 1));

        // Only what was edited counts as changed, not the pages that were made since.
        ContentOf(document, 3);
        document.CaptureChangedObjects().Changed.Should().HaveCount(2);

        using var saved = PdfDocument.Open(document.SaveToBytes());
        saved.PageCount.Should().Be(60);
        ContentOf(saved, 60).Should().Be("% page 60\n");
        saved.GetPage(2).Rotation.Should().Be(90);
    }

    [Fact]
    public async Task A_page_that_cannot_be_made_is_empty_and_told()
    {
        using var document = Open(pages: 4, workers: 2, damaged: 2);
        await document.Parts!.Whole.WaitAsync(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);

        document.Parts.Failures.Should().ContainSingle().Which.Part.Should().Be(2);
        document.GetPage(3).GetContentStreamBytes().Should().BeEmpty();
        ContentOf(document, 4).Should().Be("% page 4\n");
        document.DescribeUnreadableObjects().Should().StartWith("One part of this file is damaged");
    }

    [Fact]
    public async Task Closing_the_document_stops_the_work_and_whoever_waits_for_a_page()
    {
        using var go = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var document = Open(pages: 50, workers: 1, before: part =>
        {
            if (part == 0)
                return;
            started.Set();
            go.Wait(TimeSpan.FromMinutes(1));
        });
        started.Wait(TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken).Should().BeTrue();
        var waiting = Task.Run(() => ContentOf(document, 2), TestContext.Current.CancellationToken);
        var parts = document.Parts!;

        document.Dispose();
        await waiting.Invoking(task => task.WaitAsync(TimeSpan.FromMinutes(1))).Should().ThrowAsync<ObjectDisposedException>();
        go.Set();
        await parts.Invoking(p => p.Whole.WaitAsync(TimeSpan.FromMinutes(1))).Should().ThrowAsync<OperationCanceledException>();

        await Task.Delay(100, TestContext.Current.CancellationToken);
        _made.Should().Equal(0, 1);
        File.Delete(_path);
    }

    private PdfDocument Open(int pages, int workers, int? damaged = null, Action<int>? before = null)
    {
        using var start = PdfDocument.CreateNew();
        var parent = start.Catalog.GetReference("Pages");
        var made = Enumerable.Range(1, pages).Select(page => new PdfDictionary
        {
            ["Type"] = new PdfName("Page"),
            ["Parent"] = parent,
            ["MediaBox"] = new PdfArray(new PdfInteger(0), new PdfInteger(0), new PdfInteger(100 + page), new PdfInteger(100)),
        }).ToArray();
        var tree = (PdfDictionary)start.Resolve(parent);
        tree["Kids"] = new PdfArray(made.Select(page => (PdfObject)start.AddIndirectObject(page)).ToArray());
        tree.SetInt("Count", pages);

        var first = start.NextFreeObjectNumber;
        var numbers = new (int First, int Count)[pages];
        for (var i = 0; i < pages; i++)
        {
            numbers[i] = (first + (i * NumbersPerPage), NumbersPerPage);
            made[i]["Contents"] = new PdfReference(numbers[i].First, 0);
            made[i]["Resources"] = new PdfReference(numbers[i].First + 1, 0);
        }
        return PdfFileInParts.Open(_path, start, numbers, part =>
        {
            before?.Invoke(part);
            _made.Enqueue(part);
            if (part == damaged)
                throw new InvalidDataException("Damaged.");
            return [new PdfStream(Encoding.ASCII.GetBytes($"% page {part + 1}\n")), new PdfDictionary()];
        }, workers);
    }

    private static string ContentOf(PdfDocument document, int page) =>
        Encoding.ASCII.GetString(document.GetPage(page).GetContentStreamBytes()).TrimEnd() + "\n";
}
