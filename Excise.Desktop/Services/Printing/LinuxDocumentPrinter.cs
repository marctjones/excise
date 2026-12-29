using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services.Printing;

/// <summary>
/// Prints on Linux (#2374): Excise's preview, then the desktop's own print dialog through the print
/// portal, then the pages laid out for the paper chosen there. Without a portal,
/// <see cref="LinuxCupsDocumentPrinter"/> prints through CUPS.
/// </summary>
internal sealed class LinuxDocumentPrinter(
    ILinuxPrintPortal portal, ILinuxPrintDialog dialog, LinuxCupsDocumentPrinter cups, ILogger logger) : IDocumentPrinter
{
    internal static LinuxDocumentPrinter CreateNative(ILogger logger)
    {
        var dialog = new LinuxPrintChooserDialog();
        return new(new LinuxPrintPortal(logger), dialog, LinuxCupsDocumentPrinter.CreateNative(dialog, logger), logger);
    }

    public bool IsSupported => true;

    public string UnsupportedReason => cups.UnsupportedReason;

    public bool DrawsPages => false;

    public async Task<DocumentPrintResult> PrintAsync(DocumentPrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            using var session = await portal.OpenAsync(request.CancellationToken);
            if (session != null)
                return await PrintThroughPortalAsync(session, request);
        }
        catch (OperationCanceledException) when (request.CancellationToken.IsCancellationRequested)
        {
            return DocumentPrintResult.Cancelled;
        }
#pragma warning disable CA1031 // print boundary: the failure is returned as the print result the user sees
        catch (Exception ex)
        {
            logger.LogError(ex, "Printing through the portal failed");
            return DocumentPrintResult.Fail(UiText.Format(Strings.PrintingFailed, ex.Message));
        }
#pragma warning restore CA1031
        return await cups.PrintAsync(request);
    }

    private async Task<DocumentPrintResult> PrintThroughPortalAsync(ILinuxPrintPortalSession session, DocumentPrintRequest request)
    {
        var cancellationToken = request.CancellationToken;
        var pages = await File.ReadAllBytesAsync(request.PdfPath, cancellationToken);
        using var document = await Task.Run(() => PdfDocument.Open(pages), cancellationToken);
        if (document.PageCount < 1)
            return DocumentPrintResult.Fail(LinuxCupsDocumentPrinter.NoPagesMessage);

        var ticket = await dialog.ShowAsync(
            request.Owner, new LinuxPrintOffer(document, [], request.Scaling, SystemDialog: true));
        if (ticket.Outcome == LinuxPrintDialogOutcome.Cancelled)
            return DocumentPrintResult.Cancelled;
        if (ticket.Outcome == LinuxPrintDialogOutcome.Failed)
            return DocumentPrintResult.Fail(ticket.Error ?? LinuxCupsDocumentPrinter.DialogFailedMessage);

        var window = PortalWindow(request.Owner);
        if (await session.PrepareAsync(window, request.JobTitle, ticket.Paper, cancellationToken) is not { } setup)
            return DocumentPrintResult.Cancelled;

        var chosen = PrintPageSequence.Build(document.PageCount, setup.Ranges, 1, collate: true);
        if (chosen.Count == 0)
            return DocumentPrintResult.Fail(LinuxCupsDocumentPrinter.NoPagesMessage);

        using var sheets = await PrintSheetFile.WriteAsync(
            request.PdfPath, pages, chosen, setup.Paper ?? ticket.Paper.Area, ticket.Scaling ?? request.Scaling, cancellationToken,
            setup.Zoom);
        logger.LogInformation("Sending {Sheets} sheet(s) to the print portal", chosen.Count);
        return await session.PrintAsync(window, request.JobTitle, sheets.Path, setup.Token, cancellationToken)
            ? DocumentPrintResult.Printed
            : DocumentPrintResult.Cancelled;
    }

    /// <summary>The window as the portal names it, so its dialog stays in front of it.</summary>
    private static string PortalWindow(Window? owner) =>
        owner?.TryGetPlatformHandle() is { HandleDescriptor: "XID" } handle ? $"x11:{handle.Handle:x}" : string.Empty;
}
