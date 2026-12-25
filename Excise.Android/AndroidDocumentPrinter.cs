using System;
using System.IO;
using System.Threading.Tasks;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Print;
using Android.Runtime;
using Excise.App.Services.Printing;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;

namespace Excise.Android;

/// <summary>
/// Prints through Android's own dialog (#2682), which has the printers, Save as PDF, the paper, the range of
/// pages and the preview. It asks for a PDF, and gets one whose pages Excise has drawn.
/// </summary>
/// <param name="screen">The app's screen: Android lets nothing else open the dialog.</param>
internal sealed class AndroidDocumentPrinter(Func<Activity?> screen, ILogger logger) : IDocumentPrinter
{
    public bool IsSupported => true;

    public string UnsupportedReason => "";

    /// <summary>Android draws the file it is given, so the file holds the pages as Excise draws them.</summary>
    public bool DrawsPages => false;

    public async Task<DocumentPrintResult> PrintAsync(DocumentPrintRequest request)
    {
        // For the dialog's range of pages.
        var pages = await Task.Run(() =>
        {
            using var copy = PdfDocument.Open(request.PdfPath);
            return copy.PageCount;
        });
        if (screen() is not { } activity || activity.GetSystemService(Context.PrintService) is not PrintManager manager)
            return DocumentPrintResult.Fail("Android's print service is not available.");

        using var pagesToPrint = new Pages(request, pages, logger);
        using var job = manager.Print(request.JobTitle, pagesToPrint, null);
        await pagesToPrint.Finished;
        // Android does not say yet whether the job was sent or the dialog cancelled, so a cancelled one can count as
        // printed. On a phone nothing is shown for either.
        return job?.IsCancelled == true ? DocumentPrintResult.Cancelled : DocumentPrintResult.Printed;
    }

    /// <summary>What Android asks while its dialog is open. It calls these on the UI thread.</summary>
    private sealed class Pages(DocumentPrintRequest request, int count, ILogger logger) : PrintDocumentAdapter
    {
        // Asynchronous, so the copy is not deleted in the middle of Android's last call.
        private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Finished => _finished.Task;

        // The pages keep their own size, and Android puts them on the paper that is chosen, so another choice of
        // paper changes nothing here.
        public override void OnLayout(PrintAttributes? oldAttributes, PrintAttributes? newAttributes,
            CancellationSignal? cancellationSignal, LayoutResultCallback? callback, Bundle? extras)
        {
            using var builder = new PrintDocumentInfo.Builder(FileName(request.JobTitle));
            builder.SetContentType(PrintContentType.Document);
            builder.SetPageCount(count);
            callback?.OnLayoutFinished(builder.Build(), changed: oldAttributes == null);
        }

        // Every page, whatever was asked for: Android takes the chosen ones from them.
        public override void OnWrite(PageRange[]? pages, ParcelFileDescriptor? destination,
            CancellationSignal? cancellationSignal, WriteResultCallback? callback)
        {
            if (destination == null || callback == null)
                return;
            _ = WriteAsync(destination, cancellationSignal, callback);
        }

        private async Task WriteAsync(ParcelFileDescriptor destination, CancellationSignal? cancelled, WriteResultCallback callback)
        {
            try
            {
                await Task.Run(() =>
                {
                    using var stream = new ParcelFileDescriptor.AutoCloseOutputStream(destination);
                    using var output = new OutputStreamInvoker(stream);
                    using var copy = File.OpenRead(request.PdfPath);
                    copy.CopyTo(output);
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Java.IO.IOException)
            {
                // Android closes its end when the dialog goes, and asks again after another choice.
                if (cancelled?.IsCanceled == true)
                {
                    callback.OnWriteCancelled();
                    return;
                }
                logger.LogError(ex, "The pages could not be given to Android's print service");
                callback.OnWriteFailed((string?)null);
                return;
            }
            if (cancelled?.IsCanceled == true)
                callback.OnWriteCancelled();
            else
                callback.OnWriteFinished([PageRange.AllPages!]);
        }

        public override void OnFinish() => _finished.TrySetResult();

        /// <summary>What Save as PDF suggests.</summary>
        private static string FileName(string title) =>
            title.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? title : title + ".pdf";
    }
}
