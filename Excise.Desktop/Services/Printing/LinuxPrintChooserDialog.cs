using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.App.ViewModels;

namespace Excise.App.Services.Printing;

/// <summary>
/// The production <see cref="ILinuxPrintDialog"/> (#1710): excise's own
/// chooser window, shown modal to the main window.
/// </summary>
/// <remarks>
/// This is the only piece of the Linux print path that needs a window, which
/// is why it is a seam: every test — including the one that prints through a
/// real CUPS queue in a container — supplies a scripted ticket instead, the
/// same split the Windows printer uses for <c>PrintDlgExW</c>.
/// </remarks>
internal sealed class LinuxPrintChooserDialog : ILinuxPrintDialog
{
    internal const string NeedsWindowMessage =
        "The printer chooser needs the excise window, and none was found.";

    public async Task<LinuxPrintTicket> ShowAsync(
        Window? owner,
        LinuxPrintOffer offer)
    {
        ArgumentNullException.ThrowIfNull(offer);
        if (!offer.SystemDialog && offer.Queues.Count == 0)
            return LinuxPrintTicket.Fail(LinuxCupsDocumentPrinter.NoQueuesMessage);
        if (offer.Document.PageCount < 1)
            return LinuxPrintTicket.Fail(LinuxCupsDocumentPrinter.NoPagesMessage);
        if (owner == null)
            return LinuxPrintTicket.Fail(NeedsWindowMessage);

        var paper = PrintPaper.Usual;
        await using var preview = new PrintPreviewViewModel(offer.Document, paper, offer.Scaling);
        var viewModel = new LinuxPrintDialogViewModel(
            offer.Queues, offer.Document.PageCount, offer.SystemDialog, offer.Scaling, paper, preview);
        var window = new Views.LinuxPrintDialog { DataContext = viewModel };
        await window.ShowOwnedDialog(owner);
        return viewModel.Ticket ?? LinuxPrintTicket.Cancelled;
    }
}
