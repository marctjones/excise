using System.Diagnostics;
using System.Reactive.Linq;
using AwesomeAssertions;
using Avalonia.Threading;
using Excise.App.Models;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Excise.App.Views;
using Excise.App.Workspace;
using Excise.TestSupport;
using Harness = Excise.App.Tests.UI.MultiDocumentSessionTests.Harness;

namespace Excise.App.Tests.UI;

/// <summary>
/// #2704: with a file open that was built to hang a reader, the window keeps answering, the file can be
/// closed, and a document in another tab is unharmed. <c>HangingFileTests</c> in Excise.Cli.Tests runs the
/// files that use up memory, each in its own process.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class HangingFileAppTests : IDisposable
{
    private const string OrdinaryText = "Ordinary neighbour";
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(3);

    private readonly string _folder = Directory.CreateTempSubdirectory("excise-hanging-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [FixedAvaloniaTheory(Timeout = 60000)]
    [InlineData("action-loop")]
    [InlineData("outline-loop")]
    [InlineData("object-streams-extend-each-other")]
    [InlineData("object-streams-inside-each-other")]
    [InlineData("endless-script")]
    [InlineData("long-calculator-function")]
    public async Task TheWindowAnswers_TheFileCloses_AndTheOtherTabIsUnharmed(string name)
    {
        var ordinary = Path.Combine(_folder, "ordinary.pdf");
        TestPdfGenerator.CreateSimpleTextPdf(ordinary, OrdinaryText);
        var hostile = Path.Combine(_folder, $"{name}.pdf");
        await File.WriteAllBytesAsync(hostile, HangingFileFixtures.All.Single(f => f.Name == name).Build());

        using var harness = new Harness();
        var first = harness.OpenWindow(DocumentOpenMode.NewTab);
        await harness.Workspace.OpenDocumentsAsync([ordinary], first);
        var tabs = ((MainWindow)first.Window!).DocumentTabs!;

        var clock = Stopwatch.StartNew();
        var last = TimeSpan.Zero;
        var longest = TimeSpan.Zero;
        var heartbeat = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input, (_, _) =>
        {
            longest = clock.Elapsed - last > longest ? clock.Elapsed - last : longest;
            last = clock.Elapsed;
        });
        heartbeat.Start();
        try
        {
            await harness.Workspace.OpenDocumentsAsync([hostile], first);
            tabs.Tabs.Should().HaveCount(2);
            await Task.Delay(TimeSpan.FromSeconds(2));

            await tabs.Tabs[1].CloseCommand.Execute();
            await Task.Delay(200);
        }
        finally
        {
            heartbeat.Stop();
        }

        longest.Should().BeLessThan(LongestPause, "the window must keep answering");
        last.Should().BeGreaterThan(TimeSpan.FromSeconds(1), "the check itself ran");
        tabs.Tabs.Should().ContainSingle().Which.Title.Should().Be("ordinary.pdf");
        first.ViewModel.PdfCoreDocument!.GetPage(1).Text.Should().Contain(OrdinaryText);
    }
}
