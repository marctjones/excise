using System.Threading.Tasks;
using Excise.App.Services.Printing;
using Excise.App.Tests.Utilities.Fakes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Excise.App.Tests.Printing;

/// <summary>Linux without its print window: the choices go through <c>lp</c> and CUPS to the printer.</summary>
internal sealed class CupsUnattendedPrinting(VirtualPrinter printer) : IUnattendedPrinting
{
    public IDocumentPrinter Answering(PrintChoice choice) =>
        new LinuxCupsDocumentPrinter(
            new CupsProcessRunner(),
            new ScriptedLinuxPrintDialog(
                LinuxPrintTicket.Print(VirtualPrinter.QueueName, choice.Pages is { } pages ? [pages] : [], choice.Copies) with
                {
                    Paper = choice.Paper,
                    Scaling = choice.Scaling,
                }),
            NullLogger.Instance);

    public Task<ReceivedJob> ReceiveAsync() => printer.ReceiveAsync(UnattendedPrinting.JobTimeout);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
