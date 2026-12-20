using AwesomeAssertions;
using Excise.App.Services;
using Excise.App.Tests.Utilities;
using Excise.Core.Document;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Unit;

public sealed class DocumentTextIndexSessionTests : IDisposable
{
    private readonly List<string> _files = [];

    [Fact]
    public async Task Start_IndexesNothing_UntilABuildIsRequested()
    {
        // #2311: most opens never search, so opening must not extract text.
        using var document = OpenDocument(pageCount: 3);
        using var session = NewSession();

        session.Start(document);
        await session.BuildCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        session.Current!.PagesIndexed.Should().Be(0);

        session.RequestBuild();
        await session.BuildCompletion.WaitAsync(TimeSpan.FromSeconds(5));

        session.Current.PageCount.Should().Be(3);
        session.Current.IsReady.Should().BeTrue();
    }

    [Fact]
    public async Task Start_AfterARequest_BuildsTheReplacementAtOnce()
    {
        // An edit or save replaces the index; a document someone searched keeps
        // its index without waiting for the bar to open again.
        using var firstDocument = OpenDocument(pageCount: 2);
        using var secondDocument = OpenDocument(pageCount: 4);
        using var session = NewSession();
        session.Start(firstDocument);
        session.RequestBuild();
        var firstIndex = session.Current;

        session.Start(secondDocument);
        await session.BuildCompletion.WaitAsync(TimeSpan.FromSeconds(5));

        session.Current.Should().NotBeSameAs(firstIndex);
        session.Current!.PageCount.Should().Be(4);
        session.Current.IsReady.Should().BeTrue();
    }

    [Fact]
    public async Task Cancel_ClearsCurrent_AndTheRequest()
    {
        using var document = OpenDocument(pageCount: 2);
        using var session = NewSession();
        session.Start(document);
        session.RequestBuild();
        var build = session.BuildCompletion;

        session.Cancel();
        await build.WaitAsync(TimeSpan.FromSeconds(5));
        session.Current.Should().BeNull();
        session.BuildRequested.Should().BeFalse();

        session.Start(document);
        await session.BuildCompletion.WaitAsync(TimeSpan.FromSeconds(5));
        session.Current!.PagesIndexed.Should().Be(0, "the next document starts unrequested");
    }

    private static DocumentTextIndexSession NewSession() =>
        new(NullLogger<DocumentTextIndexSession>.Instance);

    private PdfDocument OpenDocument(int pageCount)
    {
        var path = Path.Combine(Path.GetTempPath(), $"excise-index-session-{Guid.NewGuid():N}.pdf");
        _files.Add(path);
        TestPdfGenerator.CreateMultiPagePdf(path, pageCount);
        return PdfDocument.Open(path);
    }

    public void Dispose()
    {
        foreach (var file in _files)
        {
            try { File.Delete(file); } catch { }
        }
    }
}
