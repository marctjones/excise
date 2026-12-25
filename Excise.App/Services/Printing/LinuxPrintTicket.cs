using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.Core.Document;

namespace Excise.App.Services.Printing;

/// <summary>What the user chose in the Linux printer chooser (#1710).</summary>
internal enum LinuxPrintDialogOutcome
{
    Print,
    Cancelled,
    Failed,
}

/// <summary>
/// The Linux printer chooser's answer (#1710). <paramref name="Ranges"/> is
/// empty for "All pages". <paramref name="Copies"/> is handed to CUPS as
/// <c>-n</c>: unlike Windows, excise never produces copies itself, because the
/// queue's own filters do it.
/// </summary>
internal sealed record LinuxPrintTicket(
    LinuxPrintDialogOutcome Outcome,
    string QueueName,
    IReadOnlyList<PrintPageRange> Ranges,
    int Copies,
    bool Collate,
    string? Error = null)
{
    /// <summary>The paper to lay the pages out for.</summary>
    internal PrintPaper Paper { get; init; } = PrintPaper.Usual;

    /// <summary>The scaling chosen for this job, or null for the one in Preferences.</summary>
    internal PrintScalingMode? Scaling { get; init; }

    internal static LinuxPrintTicket Cancelled { get; } =
        new(LinuxPrintDialogOutcome.Cancelled, string.Empty, Array.Empty<PrintPageRange>(), 1, true);

    internal static LinuxPrintTicket Fail(string error) =>
        new(LinuxPrintDialogOutcome.Failed, string.Empty, Array.Empty<PrintPageRange>(), 1, true, error);

    internal static LinuxPrintTicket Print(
        string queueName,
        IReadOnlyList<PrintPageRange>? ranges = null,
        int copies = 1,
        bool collate = true) =>
        new(LinuxPrintDialogOutcome.Print, queueName, ranges ?? Array.Empty<PrintPageRange>(), copies, collate);
}

/// <summary>What the print window is opened with.</summary>
/// <param name="Document">The pages as they will print. Nothing else reads it while the window is open.</param>
/// <param name="Queues">The printers to choose from. Empty when <paramref name="SystemDialog"/>.</param>
/// <param name="Scaling">The scaling in Preferences.</param>
/// <param name="SystemDialog">The desktop's dialog follows, so the window leaves printer, copies and pages to it.</param>
internal sealed record LinuxPrintOffer(
    PdfDocument Document, IReadOnlyList<CupsPrintQueue> Queues, PrintScalingMode Scaling, bool SystemDialog);

/// <summary>
/// Shows Excise's print window (#1710, #2374): a preview, paper and scaling, and without a system
/// dialog also the printer, copies and pages. Called on the UI thread.
/// </summary>
internal interface ILinuxPrintDialog
{
    Task<LinuxPrintTicket> ShowAsync(Window? owner, LinuxPrintOffer offer);
}
