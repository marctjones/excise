using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Excise.App.Services.Printing;

namespace Excise.App.Tests.Printing;

/// <summary>
/// macOS without the print sheet: the app's own print operation, with the sheet's choices set on it, run by
/// <c>tools/Excise.MacPrint</c>, because AppKit prints only on a program's first thread.
/// </summary>
internal sealed class MacUnattendedPrinting(VirtualPrinter printer) : IUnattendedPrinting
{
    /// <summary>macOS turns the letters into shapes.</summary>
    public byte[]? HandedOver { get; private set; }

    public IDocumentPrinter Answering(PrintChoice choice) => new Printer(this, choice);

    public Task<ReceivedJob> ReceiveAsync() => printer.ReceiveAsync(UnattendedPrinting.JobTimeout);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private sealed class Printer(MacUnattendedPrinting printing, PrintChoice choice) : IDocumentPrinter
    {
        public bool IsSupported => true;

        public string UnsupportedReason => "";

        public bool DrawsPages => false;

        public async Task<DocumentPrintResult> PrintAsync(DocumentPrintRequest request)
        {
            static string Text(double number) => number.ToString(CultureInfo.InvariantCulture);
            printing.HandedOver = await File.ReadAllBytesAsync(request.PdfPath);
            try
            {
                await VirtualPrinter.RunAsync(
                    "dotnet", Path.Combine(AppContext.BaseDirectory, "Excise.MacPrint.dll"),
                    request.PdfPath, VirtualPrinter.QueueName, request.Scaling.ToString(),
                    Text(Math.Round(choice.Paper.Width * 72)), Text(Math.Round(choice.Paper.Height * 72)),
                    Text(choice.Pages?.From ?? 0), Text(choice.Pages?.To ?? 0), Text(choice.Copies));
                return DocumentPrintResult.Printed;
            }
            catch (InvalidOperationException ex)
            {
                return DocumentPrintResult.Fail(ex.Message);
            }
        }
    }
}
