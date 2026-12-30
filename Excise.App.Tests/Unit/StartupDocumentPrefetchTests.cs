using System;
using System.IO;
using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Excise.Core.Document;

namespace Excise.App.Tests.Unit;

/// <summary>
/// #2520: the document named on the command line is parsed while the window is built.
/// The open that follows takes it for the same path only, once, and a prefetch that
/// failed leaves that open to run, and fail or ask for a password, as it always did.
/// </summary>
public sealed class StartupDocumentPrefetchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"excise-prefetch-{Guid.NewGuid():N}");

    public StartupDocumentPrefetchTests()
    {
        Directory.CreateDirectory(_dir);
        StartupDocumentPrefetch.Discard();
    }

    [Fact]
    public void LoadDocument_TakesThePrefetchedDocument_ForTheSamePathOnce()
    {
        var path = Write("a.pdf", TestPdfGenerator.CreateSimplePdf("Prefetched"));
        StartupDocumentPrefetch.Start(path);
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);

        service.LoadDocument(Path.Combine(_dir, ".", "a.pdf"));

        service.GetCurrentDocument()!.PageCount.Should().Be(1);
        StartupDocumentPrefetch.TryTake(path).Should().BeNull("a prefetch is taken once");
        service.CloseDocument();
    }

    [Fact]
    public void AnotherPath_DoesNotTakeIt()
    {
        var first = Write("first.pdf", TestPdfGenerator.CreateSimplePdf("First"));
        var second = Write("second.pdf", TestPdfGenerator.CreateSimplePdf("Second"));
        StartupDocumentPrefetch.Start(first);

        StartupDocumentPrefetch.TryTake(second).Should().BeNull();
        using var taken = StartupDocumentPrefetch.TryTake(first);
        taken.Should().NotBeNull();
    }

    [Fact]
    public void AFailedPrefetch_LeavesTheOpenToFailAsBefore()
    {
        var path = Write("broken.pdf", "not a pdf"u8.ToArray());
        StartupDocumentPrefetch.Start(path);
        var service = new PdfDocumentService(NullLogger<PdfDocumentService>.Instance);

        var open = () => service.LoadDocument(path);

        open.Should().Throw<Exception>();
        StartupDocumentPrefetch.TryTake(path).Should().BeNull();
    }

    public void Dispose()
    {
        StartupDocumentPrefetch.Discard();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // A file the test left open; the temp folder is cleaned later.
        }
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }
}
