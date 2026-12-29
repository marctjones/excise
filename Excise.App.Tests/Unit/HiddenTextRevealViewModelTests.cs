using System;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Excise.App.Tests.Utilities;
using Excise.App.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Excise.App.Tests.Unit;

/// <summary>
/// <see cref="HiddenTextRevealViewModel"/> against a fake host (#2150): the guards that decide
/// whether a scan starts and whether its result is still wanted when it lands. The end-to-end
/// reveal through the main view-model is <see cref="RevealHiddenTextTests"/>.
/// </summary>
[Collection("AvaloniaTests")]
public sealed class HiddenTextRevealViewModelTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hidden-reveal-{Guid.NewGuid():N}.pdf");

    public void Dispose()
    {
        if (File.Exists(_path)) try { File.Delete(_path); } catch { }
    }

    private sealed class FakeHost : IHiddenTextHost
    {
        public Task WaitForAllPagesAsync() => Task.CompletedTask;
        public bool IsDocumentLoaded { get; set; }
        public string CurrentFilePath { get; set; } = string.Empty;
        public int CurrentPageIndex { get; set; }
    }

    [FixedAvaloniaFact]
    public void Reveal_WithNoDocumentLoaded_StartsNoScan()
    {
        var host = new FakeHost { IsDocumentLoaded = false, CurrentFilePath = "ignored.pdf" };
        var reveal = new HiddenTextRevealViewModel(NullLogger.Instance, host);

        reveal.RevealHiddenText = true;

        reveal.IsHiddenTextScanInProgress.Should().BeFalse("no document, nothing to scan");
        reveal.HiddenTextHighlights.Should().BeEmpty();
    }

    [FixedAvaloniaFact]
    public async Task Reveal_PublishesTheHiddenText_ForTheHostsPage()
    {
        File.WriteAllBytes(_path, RevealHiddenTextTests.BuildBadRedactionPdf("SECRET INFO 12345"));
        var host = new FakeHost { IsDocumentLoaded = true, CurrentFilePath = _path, CurrentPageIndex = 0 };
        var reveal = new HiddenTextRevealViewModel(NullLogger.Instance, host);

        reveal.RevealHiddenText = true;
        reveal.IsHiddenTextScanInProgress.Should().BeTrue();
        await WaitForScanAsync(reveal);

        // One highlight for the one covered line. What text it carries is pinned end to end,
        // with its oracle reasoning, by RevealHiddenTextTests; this class pins the guards.
        reveal.HiddenTextHighlights.Should().ContainSingle();
    }

    [FixedAvaloniaFact]
    public async Task ScanResult_IsDiscarded_WhenTheHostMovedPageBeforeItLanded()
    {
        File.WriteAllBytes(_path, RevealHiddenTextTests.BuildBadRedactionPdf("SECRET INFO 12345"));
        var host = new FakeHost { IsDocumentLoaded = true, CurrentFilePath = _path, CurrentPageIndex = 0 };
        var reveal = new HiddenTextRevealViewModel(NullLogger.Instance, host);

        reveal.RevealHiddenText = true;
        // The scan publishes through the UI thread, which this test holds until it awaits, so
        // the page change is always seen before the result is applied.
        host.CurrentPageIndex = 1;
        await WaitForScanAsync(reveal);

        reveal.HiddenTextHighlights.Should().BeEmpty("a scan of page 1 must not paint on page 2");
    }

    private static async Task WaitForScanAsync(HiddenTextRevealViewModel reveal)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (reveal.IsHiddenTextScanInProgress && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        reveal.IsHiddenTextScanInProgress.Should().BeFalse("the hidden-text scan should complete");
    }
}
