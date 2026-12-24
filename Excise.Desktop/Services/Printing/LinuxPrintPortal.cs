using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Tmds.DBus.Protocol;

namespace Excise.App.Services.Printing;

/// <summary>The desktop's print dialog. A seam, so that tests answer without a desktop.</summary>
internal interface ILinuxPrintPortal
{
    /// <summary>Null when this desktop has no print portal.</summary>
    Task<ILinuxPrintPortalSession?> OpenAsync(CancellationToken cancellationToken);
}

/// <summary>One print job's conversation with the portal.</summary>
internal interface ILinuxPrintPortalSession : IDisposable
{
    /// <summary>Show the dialog. Null when the user cancels it.</summary>
    Task<PortalPrintSetup?> PrepareAsync(string window, string title, PrintPaper paper, CancellationToken cancellationToken);

    /// <summary>Print the file as chosen in <see cref="PrepareAsync"/>. False when it is cancelled.</summary>
    Task<bool> PrintAsync(string window, string title, string path, uint token, CancellationToken cancellationToken);
}

/// <param name="Token">Names the choices when the file is sent.</param>
/// <param name="Paper">Null when the portal did not say.</param>
/// <param name="Ranges">The chosen pages, from 1. Empty for all.</param>
/// <param name="Zoom">The dialog's own scale, which it leaves to the application. 1 is unchanged.</param>
internal sealed record PortalPrintSetup(uint Token, PrintableArea? Paper, IReadOnlyList<PrintPageRange> Ranges, double Zoom = 1);

/// <summary>
/// <c>org.freedesktop.portal.Print</c> over the session bus (#2374). The portal does copies, collation,
/// double-sided and several pages on a sheet; the application leaves out the other pages and scales.
/// </summary>
internal sealed class LinuxPrintPortal(ILogger logger, string? address = null) : ILinuxPrintPortal
{
    private const string Service = "org.freedesktop.portal.Desktop";
    private const string DesktopPath = "/org/freedesktop/portal/desktop";
    private const string PrintInterface = "org.freedesktop.portal.Print";
    private const string RequestInterface = "org.freedesktop.portal.Request";

    /// <summary>The portal starts on its first call.</summary>
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(10);

    public async Task<ILinuxPrintPortalSession?> OpenAsync(CancellationToken cancellationToken)
    {
        if ((address ?? DBusAddress.Session) is not { Length: > 0 } bus)
            return null;
        DBusConnection? connection = null;
        try
        {
            connection = new DBusConnection(bus);
            await connection.ConnectAsync().AsTask().WaitAsync(StartTimeout, cancellationToken);
            // The property is there only when something on this desktop implements printing.
            var version = await connection.CallMethodAsync(
                VersionRequest(connection), static (Message message, object? _) => message.GetBodyReader().ReadVariantValue().GetUInt32())
                .WaitAsync(StartTimeout, cancellationToken);
            logger.LogInformation("Printing through the desktop's print portal, version {Version}", version);
            var session = new Session(connection);
            connection = null;
            return session;
        }
        catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or IOException)
        {
            logger.LogInformation("No print portal: {Reason}", ex.Message);
            return null;
        }
        finally
        {
            connection?.Dispose();
        }
    }

    private static MessageBuffer VersionRequest(DBusConnection connection)
    {
        using var message = connection.GetMessageWriter();
        message.WriteMethodCallHeader(Service, DesktopPath, "org.freedesktop.DBus.Properties", "Get", "ss");
        message.WriteString(PrintInterface);
        message.WriteString("version");
        return message.CreateMessage();
    }

    /// <summary>The dialog's answer, from the portal's <c>settings</c> and <c>page-setup</c>.</summary>
    internal static PortalPrintSetup ReadSetup(Dictionary<string, VariantValue> results)
    {
        var settings = results.TryGetValue("settings", out var s) ? s.GetDictionary<string, VariantValue>() : [];
        var page = results.TryGetValue("page-setup", out var p) ? p.GetDictionary<string, VariantValue>() : [];

        // Millimetres, for the sheet upright.
        double Inches(string key) => page.TryGetValue(key, out var value) && value.Type == VariantValueType.Double
            ? value.GetDouble() / 25.4
            : 0;
        PrintableArea? paper = Inches("Width") > 0 && Inches("Height") > 0
            ? new(Inches("Width"), Inches("Height"), Inches("MarginLeft"), Inches("MarginTop"), Inches("MarginRight"), Inches("MarginBottom"))
            : null;

        var ranges = Text(settings, "print-pages") == "ranges" ? ReadRanges(Text(settings, "page-ranges")) : [];
        var zoom = double.TryParse(Text(settings, "scale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent) && percent > 0
            ? percent / 100
            : 1;
        return new(results["token"].GetUInt32(), paper, ranges, zoom);
    }

    /// <summary><c>0-2,4</c>, counted from 0.</summary>
    internal static IReadOnlyList<PrintPageRange> ReadRanges(string text)
    {
        var ranges = new List<PrintPageRange>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var ends = part.Split('-');
            if (int.TryParse(ends[0], NumberStyles.None, CultureInfo.InvariantCulture, out var from) &&
                int.TryParse(ends[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var to))
                ranges.Add(new PrintPageRange(from + 1, to + 1));
            else
                throw new FormatException($"The print dialog returned pages Excise cannot read: {text}");
        }
        return ranges;
    }

    private static string Text(Dictionary<string, VariantValue> values, string key) =>
        values.TryGetValue(key, out var value) && value.Type == VariantValueType.String ? value.GetString() : string.Empty;

    private sealed class Session(DBusConnection connection) : ILinuxPrintPortalSession
    {
        // The first value of a Response signal.
        private const uint Succeeded = 0;
        private const uint Cancelled = 1;

        private static readonly string[] PrintToFileFormats = ["pdf"];

        private int _requests;

        public async Task<PortalPrintSetup?> PrepareAsync(
            string window, string title, PrintPaper paper, CancellationToken cancellationToken)
        {
            // GNOME answers "ended some other way" when the dialog is closed rather than cancelled.
            var (code, results) = await RequestAsync(
                token =>
                {
                    using var message = connection.GetMessageWriter();
                    message.WriteMethodCallHeader(Service, DesktopPath, PrintInterface, "PreparePrint", "ssa{sv}a{sv}a{sv}");
                    message.WriteString(window);
                    message.WriteString(title);
                    message.WriteDictionary(Array.Empty<KeyValuePair<string, VariantValue>>());
                    message.WriteDictionary(new KeyValuePair<string, VariantValue>[]
                    {
                        new("PPDName", paper.Name),
                        new("DisplayName", paper.Name),
                        new("Width", paper.WidthMillimetres),
                        new("Height", paper.HeightMillimetres),
                        new("MarginTop", PrintPaper.UsualMargin * 25.4),
                        new("MarginBottom", PrintPaper.UsualMargin * 25.4),
                        new("MarginLeft", PrintPaper.UsualMargin * 25.4),
                        new("MarginRight", PrintPaper.UsualMargin * 25.4),
                        new("Orientation", "portrait"),
                    });
                    message.WriteDictionary(new KeyValuePair<string, VariantValue>[]
                    {
                        new("handle_token", token),
                        new("supported_output_file_formats", VariantValue.Array(PrintToFileFormats)),
                    });
                    return message.CreateMessage();
                },
                cancellationToken);
            return code == Succeeded ? ReadSetup(results) : null;
        }

        public async Task<bool> PrintAsync(string window, string title, string path, uint printToken, CancellationToken cancellationToken)
        {
            using var file = File.OpenHandle(path);
            var (code, _) = await RequestAsync(
                token =>
                {
                    using var message = connection.GetMessageWriter();
                    message.WriteMethodCallHeader(Service, DesktopPath, PrintInterface, "Print", "ssha{sv}");
                    message.WriteString(window);
                    message.WriteString(title);
                    message.WriteHandle(file);
                    message.WriteDictionary(new KeyValuePair<string, VariantValue>[]
                    {
                        new("handle_token", token),
                        new("token", printToken),
                    });
                    return message.CreateMessage();
                },
                cancellationToken);
            return code is Succeeded or Cancelled
                ? code == Succeeded
                : throw new IOException("The desktop could not send the pages to the printer.");
        }

        public void Dispose() => connection.Dispose();

        /// <summary>
        /// Call the portal and wait for its <c>Response</c> signal, which may take as long as the user does.
        /// </summary>
        private async Task<(uint Code, Dictionary<string, VariantValue> Results)> RequestAsync(
            Func<string, MessageBuffer> call, CancellationToken cancellationToken)
        {
            // Listen before calling, or a quick answer is missed. The path is known beforehand.
            var token = $"excise{Environment.ProcessId}_{++_requests}";
            var path = $"{DesktopPath}/request/{connection.UniqueName!.TrimStart(':').Replace('.', '_')}/{token}";
            var answer = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            using var listener = await connection.WatchSignalAsync(
                Service, path, RequestInterface, "Response",
                static (Message message, object? _) =>
                {
                    var reader = message.GetBodyReader();
                    return (reader.ReadUInt32(), reader.ReadDictionaryOfStringToVariantValue());
                },
                (Notification<(uint, Dictionary<string, VariantValue>)> signal) =>
                {
                    if (signal.HasValue)
                        answer.TrySetResult(signal.Value);
                    else
                        answer.TrySetException(signal.Exception ?? new IOException("The print portal went away."));
                },
                flags: ObserverFlags.EmitOnConnectionFailed | ObserverFlags.EmitOnReaderFailed | ObserverFlags.EmitOnOwnerChanged,
                emitOnCapturedContext: false);

            await connection.CallMethodAsync(call(token));
            try
            {
                return await answer.Task.WaitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                connection.TrySendMessage(Close(path));
                throw;
            }
        }

        private MessageBuffer Close(string path)
        {
            using var message = connection.GetMessageWriter();
            message.WriteMethodCallHeader(Service, path, RequestInterface, "Close", null, MessageFlags.NoReplyExpected);
            return message.CreateMessage();
        }
    }
}
