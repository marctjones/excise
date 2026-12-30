using Android.App;
using Android.OS;
using Android.Print;
using AwesomeAssertions;
using Excise.Android;
using Excise.App.Services.Printing;
using Microsoft.Extensions.Logging.Abstractions;
using Excise.App.Tests.Utilities;

namespace Excise.App.Tests.Unit;

/// <summary>Printing on Android (#2820): the shipped code, with a stand-in for Android's dialog.</summary>
public sealed class AndroidDocumentPrinterTests : IDisposable
{
    private readonly string _path = Path.GetTempFileName();
    private readonly PrintManager _android = new();

    public AndroidDocumentPrinterTests() => TestPdfGenerator.CreateMultiPagePdf(_path, pageCount: 3);

    public void Dispose() => File.Delete(_path);

    [Theory]
    [InlineData("Lease", "Lease.pdf")]
    [InlineData("Lease.PDF", "Lease.PDF")]
    public async Task TheDialog_IsToldTheNameAndThePages(string title, string suggested)
    {
        var printing = Print(title);
        var dialog = await _android.Dialog;
        var layout = new PrintDocumentAdapter.LayoutResultCallback();

        dialog.OnLayout(null, new PrintAttributes(), null, layout, null);
        dialog.OnLayout(new PrintAttributes(), new PrintAttributes(), null, layout, null);

        _android.Title.Should().Be(title);
        layout.Finished.Should().Equal(
            (new PrintDocumentInfo(suggested, PrintContentType.Document, 3), true),
            (new PrintDocumentInfo(suggested, PrintContentType.Document, 3), false)); // other paper, the same pages

        dialog.OnFinish();
        (await printing).Should().Be(DocumentPrintResult.Printed);
    }

    [Fact]
    public async Task EachTimeItAsks_AndroidGetsTheWholeFile_WhateverPagesItWants()
    {
        var printing = Print();
        var dialog = await _android.Dialog;

        for (var time = 0; time < 2; time++)
        {
            using var received = new MemoryStream();
            var answer = Write(dialog, received, new CancellationSignal());

            (await answer.Answer).Should().Be("finished");
            answer.Pages.Should().Equal(PageRange.AllPages!);
            received.ToArray().Should().Equal(await File.ReadAllBytesAsync(_path));
        }

        dialog.OnFinish();
        await printing;
    }

    [Fact]
    public async Task PrintingLasts_UntilTheDialogIsDone_BecauseTheFileIsDeletedThen()
    {
        var printing = Print();
        var dialog = await _android.Dialog;
        await Write(dialog, new MemoryStream(), null).Answer;

        printing.IsCompleted.Should().BeFalse();

        dialog.OnFinish();
        await printing;
    }

    [Theory]
    [InlineData(true, "cancelled")]
    [InlineData(false, "failed")]
    public async Task WhenAndroidClosesItsEnd_ItIsToldSoOnce_AndCanAskAgain(bool cancelled, string expected)
    {
        var printing = Print();
        var dialog = await _android.Dialog;

        (await Write(dialog, new ClosedPipe(), new CancellationSignal { IsCanceled = cancelled }).Answer).Should().Be(expected);
        (await Write(dialog, new MemoryStream(), null).Answer).Should().Be("finished");

        dialog.OnFinish();
        await printing;
    }

    [Fact]
    public async Task ACancelledWriteThatWentThrough_IsStillCancelled()
    {
        var printing = Print();
        var dialog = await _android.Dialog;

        (await Write(dialog, new MemoryStream(), new CancellationSignal { IsCanceled = true }).Answer).Should().Be("cancelled");

        dialog.OnFinish();
        await printing;
    }

    [Fact]
    public async Task ACancelledJob_IsNotCountedAsPrinted()
    {
        var printing = Print();
        var dialog = await _android.Dialog;
        _android.Job.IsCancelled = true;

        dialog.OnFinish();

        (await printing).Should().Be(DocumentPrintResult.Cancelled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithoutAScreenOrAPrintService_ItSaysWhy(bool hasScreen)
    {
        var printer = new AndroidDocumentPrinter(() => hasScreen ? new Activity() : null, NullLogger.Instance);

        var result = await printer.PrintAsync(Request("Lease"));

        result.Should().Be(DocumentPrintResult.Fail("Android's print service is not available."));
    }

    private Task<DocumentPrintResult> Print(string title = "Lease") =>
        new AndroidDocumentPrinter(() => new Activity { Printing = _android }, NullLogger.Instance).PrintAsync(Request(title));

    private DocumentPrintRequest Request(string title) => new(_path, title, PrintScalingMode.ShrinkOversized, Owner: null);

    private static PrintDocumentAdapter.WriteResultCallback Write(PrintDocumentAdapter dialog, Stream to, CancellationSignal? signal)
    {
        var answer = new PrintDocumentAdapter.WriteResultCallback();
        dialog.OnWrite([new PageRange()], new ParcelFileDescriptor(to, () => { }), signal, answer);
        return answer;
    }

    private sealed class ClosedPipe : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new Java.IO.IOException();
    }
}
