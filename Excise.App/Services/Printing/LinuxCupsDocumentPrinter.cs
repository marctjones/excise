using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Excise.Core.Document;
using Microsoft.Extensions.Logging;

namespace Excise.App.Services.Printing;

/// <summary>
/// Prints on Linux through CUPS where the desktop has no print portal (#1710): queues enumerated with
/// <c>lpstat</c>, the job handed to <c>lp</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the command line and not libcups.</b> PDF is CUPS's native spool
/// format and <see cref="DocumentPrintWorkflowService"/> already writes a PDF
/// for every job, so the whole Linux path is "give CUPS this file" — no
/// rasterising, no equivalent of the Windows GDI work (#1546). <c>lp</c> and
/// <c>lpstat</c> are part of CUPS itself and ship on every mainstream distro,
/// so this adds no dependency, nothing to version-match, and nothing
/// reflection-heavy that Native AOT would trip over. P/Invoking libcups would
/// buy richer status at the cost of a native dependency and ABI risk.
/// </para>
/// <para>
/// <b>Everything here fails loudly.</b> A print that quietly does nothing is
/// worse than one that says why, so each of the five ways this can go wrong —
/// the tools are missing, the scheduler is unreachable, there are no queues,
/// the chooser broke, <c>lp</c> refused the job — returns its own message
/// through <see cref="DocumentPrintResult.Fail"/>, which the view model puts
/// in front of the user. <see cref="IsSupported"/> stays true on Linux so the
/// menu item can be reached and explain itself, exactly as on the other two
/// platforms.
/// </para>
/// <para>
/// <b>Pages and scaling.</b> The file sent holds only the chosen pages, already laid out on the chosen
/// paper by <see cref="PrintSheetPdf"/>, so CUPS is told the paper and to scale nothing.
/// </para>
/// </remarks>
internal sealed class LinuxCupsDocumentPrinter : IDocumentPrinter
{
    /// <summary>The CUPS client tools this printer shells out to.</summary>
    internal const string LpCommand = "lp";
    internal const string LpstatCommand = "lpstat";

    internal const string ToolsMissingMessage =
        "Printing on Linux needs the CUPS command-line tools, and 'lpstat' could not be run. " +
        "Install the CUPS client package (for example 'sudo apt install cups-client') and try again.";

    internal const string SchedulerUnreachableMessage =
        "The CUPS printing service did not answer. Start it (for example 'sudo systemctl start cups') and try again.";

    internal const string NoQueuesMessage =
        "No printers are set up on this computer. Add one in your desktop's printer settings, " +
        "or with 'lpadmin', and try again.";

    internal const string NoPagesMessage = "The chosen page range contains no pages of this document.";

    internal const string DialogFailedMessage = "The printer chooser could not be shown.";

    /// <summary>
    /// How long a CUPS tool gets. <c>lpstat</c> blocks on an unreachable
    /// scheduler and <c>lp</c> blocks while it copies the file to the
    /// spooler, so neither may run unbounded (CLAUDE.md Pitfall 3).
    /// </summary>
    internal static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15);
    internal static readonly TimeSpan SubmitTimeout = TimeSpan.FromSeconds(120);

    private readonly ICupsProcessRunner _runner;
    private readonly ILinuxPrintDialog _dialog;
    private readonly ILogger _logger;

    internal LinuxCupsDocumentPrinter(
        ICupsProcessRunner runner,
        ILinuxPrintDialog dialog,
        ILogger logger,
        bool isSupported = true)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _dialog = dialog ?? throw new ArgumentNullException(nameof(dialog));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        IsSupported = isSupported;
    }

    /// <summary>The production printer: real subprocesses, the real chooser window.</summary>
    internal static LinuxCupsDocumentPrinter CreateNative(ILinuxPrintDialog dialog, ILogger logger) =>
        new(new CupsProcessRunner(), dialog, logger);

    public bool IsSupported { get; }

    public string UnsupportedReason => IsSupported
        ? ToolsMissingMessage
        : UnsupportedDocumentPrinter.DefaultReason;

    public bool DrawsPages => false;

    /// <summary>
    /// The queues CUPS knows about, or a failure message. Public to the
    /// printer's own tests; the print path calls it first and refuses to show
    /// a chooser with nothing in it.
    /// </summary>
    internal (IReadOnlyList<CupsPrintQueue> Queues, string? Error) ListQueues()
    {
        var destinations = _runner.Run(LpstatCommand, ["-e"], QueryTimeout);
        if (!destinations.Executed)
        {
            _logger.LogWarning("lpstat -e did not run: {Failure}", destinations.Failure);
            return (Array.Empty<CupsPrintQueue>(), ToolsMissingMessage);
        }

        var printers = _runner.Run(LpstatCommand, ["-p"], QueryTimeout);
        var defaults = _runner.Run(LpstatCommand, ["-d"], QueryTimeout);

        // `lpstat -e` exits non-zero when the scheduler is not running, and so
        // does `-p`; a zero exit from either means CUPS answered.
        if (!destinations.Succeeded && !printers.Succeeded)
        {
            var detail = destinations.Diagnostics();
            _logger.LogWarning("lpstat could not reach the CUPS scheduler: {Detail}", detail);
            return (Array.Empty<CupsPrintQueue>(),
                detail.Length > 0 ? $"{SchedulerUnreachableMessage} ({detail})" : SchedulerUnreachableMessage);
        }

        var queues = CupsPrintQueues.Parse(
            destinations.Succeeded ? destinations.StandardOutput : null,
            printers.Succeeded ? printers.StandardOutput : null,
            defaults.Succeeded ? defaults.StandardOutput : null);

        return queues.Count == 0
            ? (queues, NoQueuesMessage)
            : (queues, null);
    }

    public async Task<DocumentPrintResult> PrintAsync(DocumentPrintRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsSupported)
            return DocumentPrintResult.Fail(UnsupportedDocumentPrinter.DefaultReason);

        var cancellationToken = request.CancellationToken;
        try
        {
            var (queues, listError) = await Task.Run(ListQueues, cancellationToken);
            if (listError != null)
                return DocumentPrintResult.Fail(listError);

            // Read the whole copy into memory: no handle stays open on the
            // file, so the workflow can delete it the moment this returns.
            var pages = await File.ReadAllBytesAsync(request.PdfPath, cancellationToken);
            using var document = await Task.Run(() => PdfDocument.Open(pages), cancellationToken);
            if (document.PageCount < 1)
                return DocumentPrintResult.Fail(NoPagesMessage);

            // Back on the caller's (UI) thread for the modal chooser.
            var ticket = await _dialog.ShowAsync(
                request.Owner, new LinuxPrintOffer(document, queues, request.Scaling, SystemDialog: false));
            switch (ticket.Outcome)
            {
                case LinuxPrintDialogOutcome.Cancelled:
                    return DocumentPrintResult.Cancelled;
                case LinuxPrintDialogOutcome.Failed:
                    return DocumentPrintResult.Fail(ticket.Error ?? DialogFailedMessage);
            }

            if (string.IsNullOrWhiteSpace(ticket.QueueName))
                return DocumentPrintResult.Fail(NoQueuesMessage);
            var chosen = PrintPageSequence.Build(document.PageCount, ticket.Ranges, 1, collate: true);
            if (chosen.Count == 0)
                return DocumentPrintResult.Fail(NoPagesMessage);

            using var sheets = await PrintSheetFile.WriteAsync(
                request.PdfPath, pages, chosen, ticket.Paper.Area, ticket.Scaling ?? request.Scaling, cancellationToken);
            var arguments = BuildLpArguments(sheets.Path, request.JobTitle, ticket);
            _logger.LogInformation(
                "Sending {Pages} page(s) to CUPS queue {Queue}: {Copies} copy/copies, collate={Collate}, scaling {Scaling}",
                chosen.Count, ticket.QueueName, ticket.Copies, ticket.Collate, ticket.Scaling ?? request.Scaling);

            var submitted = await Task.Run(
                () => _runner.Run(LpCommand, arguments, SubmitTimeout),
                cancellationToken);

            if (!submitted.Executed)
            {
                _logger.LogError("lp did not run: {Failure}", submitted.Failure);
                return DocumentPrintResult.Fail(
                    submitted.Failure != null && submitted.Failure.Contains("did not finish", StringComparison.Ordinal)
                        ? $"The print job was not accepted: {submitted.Failure}"
                        : ToolsMissingMessage);
            }
            if (submitted.ExitCode != 0)
            {
                var detail = submitted.Diagnostics();
                _logger.LogError("lp exited {Exit}: {Detail}", submitted.ExitCode, detail);
                // The queue name is ours to add, and it has to be: CUPS's own
                // refusal for an unknown destination is "lp: Error - The
                // printer or class does not exist." — which printer, it does
                // not say. Measured in the container gate (#1710).
                return DocumentPrintResult.Fail(
                    detail.Length > 0
                        ? $"The printer '{ticket.QueueName}' did not accept the job: {detail}"
                        : $"The printer '{ticket.QueueName}' did not accept the job (lp exited with code {submitted.ExitCode}).");
            }

            var jobId = CupsPrintQueues.ParseRequestId(submitted.StandardOutput);
            _logger.LogInformation("CUPS accepted the job as {JobId}", jobId ?? "(no request id reported)");
            return DocumentPrintResult.Printed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation("Linux print cancelled");
            return DocumentPrintResult.Cancelled;
        }
#pragma warning disable CA1031 // print boundary: the failure is returned as the print result the user sees
        catch (Exception ex)
        {
            _logger.LogError(ex, "Linux print failed");
            return DocumentPrintResult.Fail($"Printing failed: {ex.Message}");
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// The <c>lp</c> command line for one job. Pure, so every option it can
    /// emit is pinned by a unit test without a printer.
    /// </summary>
    internal static IReadOnlyList<string> BuildLpArguments(string sheetsPath, string? jobTitle, LinuxPrintTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(sheetsPath);
        ArgumentNullException.ThrowIfNull(ticket);

        var arguments = new List<string> { "-d", ticket.QueueName };

        var title = JobTitle(jobTitle);
        if (title.Length > 0)
        {
            arguments.Add("-t");
            arguments.Add(title);
        }

        int copies = Math.Clamp(ticket.Copies, 1, PrintPageSequence.MaxCopies);
        if (copies > 1)
        {
            arguments.Add("-n");
            arguments.Add(copies.ToString(CultureInfo.InvariantCulture));
            arguments.Add("-o");
            arguments.Add(ticket.Collate ? "Collate=True" : "Collate=False");
        }

        // See the class remarks: the sheets are laid out already.
        arguments.AddRange(["-o", $"media={ticket.Paper.Name}", "-o", "print-scaling=none"]);

        // `--` so a spool path that begins with '-' is still read as a file.
        arguments.Add("--");
        arguments.Add(sheetsPath);
        return arguments;
    }

    /// <summary>
    /// A job title CUPS will take: IPP <c>job-name</c> is text, so control
    /// characters go and the length is bounded (CUPS truncates at 255 itself).
    /// </summary>
    private static string JobTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;
        var cleaned = new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return cleaned.Length <= 255 ? cleaned : cleaned[..255];
    }
}
