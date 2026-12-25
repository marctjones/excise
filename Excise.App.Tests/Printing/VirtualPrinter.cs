using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace Excise.App.Tests.Printing;

/// <summary>What a printer was sent: the document, and what it was told to do with it.</summary>
internal sealed record ReceivedJob(byte[] Document, IReadOnlyDictionary<string, string> Settings)
{
    public int Copies => Settings.TryGetValue("copies", out var copies) ? int.Parse(copies, System.Globalization.CultureInfo.InvariantCulture) : 1;
}

/// <summary>
/// A network printer that exists only inside this test: it answers CUPS on this computer's loopback address
/// and keeps what it receives. CUPS prints to it as to any driverless printer, on Linux and macOS alike.
/// Its queue is added when it is created and removed when it is disposed. The default printer never changes.
/// </summary>
internal sealed class VirtualPrinter : IAsyncDisposable
{
    /// <summary>Also in <c>scripts/run-print-tests.sh</c>, which removes the queue if the tests were killed.</summary>
    internal const string QueueName = "ExcisePrintTest";

    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(60);

    private readonly HttpListener _listener = new();
    private readonly Channel<ReceivedJob> _jobs = Channel.CreateUnbounded<ReceivedJob>();
    private readonly List<string> _log = [];
    private readonly string _address;
    private readonly Task _serving;
    private Dictionary<string, string> _settings = [];
    private int _jobNumber;

    private VirtualPrinter()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _address = $"127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add($"http://{_address}/");
        _listener.Prefixes.Add($"http://{_address.Replace("127.0.0.1", "localhost", StringComparison.Ordinal)}/"); // CUPS says so for 127.0.0.1
        _listener.Start();
        _serving = Task.Run(ServeAsync);
    }

    internal static async Task<VirtualPrinter> StartAsync()
    {
        var printer = new VirtualPrinter();
        try
        {
            // macOS finds a printer by its description (-D), not by its queue, so both are the same.
            await RunAsync("lpadmin", "-p", QueueName, "-E", "-v", $"ipp://{printer._address}/ipp/print", "-m", "everywhere",
                "-o", "printer-is-shared=false", "-D", QueueName);
            return printer;
        }
        catch
        {
            await printer.DisposeAsync();
            throw;
        }
    }

    /// <summary>The next job, whole.</summary>
    internal async Task<ReceivedJob> ReceiveAsync(TimeSpan timeout)
    {
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            return await _jobs.Reader.ReadAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            string requests;
            lock (_log)
                requests = string.Join(", ", _log);
            throw new TimeoutException(
                $"No job reached the printer in {timeout.TotalSeconds:0} s. CUPS asked it for: {requests}. " +
                await RunAsync("lpstat", "-W", "all", "-o", QueueName, "-l", "-p", QueueName));
        }
    }

    /// <summary>Drop what an earlier test did not wait for.</summary>
    internal void Forget()
    {
        while (_jobs.Reader.TryRead(out _))
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if ((await RunAsync("lpstat", "-e")).Split('\n').Any(line => line.Trim() == QueueName))
                await RunAsync("lpadmin", "-x", QueueName);
        }
        finally
        {
            _listener.Stop();
            await _serving;
            _listener.Close();
        }
    }

    internal static async Task<string> RunAsync(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        start.Environment["LC_ALL"] = "C";
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(CommandTimeout);
        try
        {
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{program} did not finish.");
        }
        var text = await output + await error;
        return process.ExitCode == 0 ? text : throw new InvalidOperationException($"{program} {string.Join(' ', arguments)}: {text}");
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return; // stopped
            }

            try
            {
                using var body = new MemoryStream();
                await context.Request.InputStream.CopyToAsync(body);
                var answer = Answer(body.ToArray());
                context.Response.ContentType = "application/ipp";
                context.Response.ContentLength64 = answer.Length;
                await context.Response.OutputStream.WriteAsync(answer);
                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException)
            {
                lock (_log)
                    _log.Add(ex.Message);
            }
        }
    }

    // ── the Internet Printing Protocol, RFC 8010 and 8011: as much as CUPS asks for ──

    private byte[] Answer(byte[] request)
    {
        const int printJob = 2, createJob = 5, sendDocument = 6, getJob = 9, getPrinter = 0xB;
        var operation = BinaryPrimitives.ReadInt16BigEndian(request.AsSpan(2));
        var (settings, document) = Read(request);
        lock (_log)
            _log.Add($"0x{operation:X2}");

        var answer = new IppAnswer(request.AsSpan(0, 2), request.AsSpan(4, 4));
        switch (operation)
        {
            case getPrinter:
                answer.Group(4);
                DescribePrinter(answer);
                break;
            case createJob:
                _settings = settings;
                DescribeJob(answer, ++_jobNumber, completed: false);
                break;
            case printJob:
                _jobs.Writer.TryWrite(new ReceivedJob(document, settings));
                DescribeJob(answer, ++_jobNumber, completed: true);
                break;
            case sendDocument:
                if (document.Length > 0)
                    _jobs.Writer.TryWrite(new ReceivedJob(document, _settings));
                DescribeJob(answer, _jobNumber, completed: true);
                break;
            case getJob:
                DescribeJob(answer, _jobNumber, completed: true);
                break;
        }
        return answer.Finish();
    }

    private void DescribeJob(IppAnswer answer, int number, bool completed)
    {
        const int pending = 3, done = 9;
        answer.Group(2);
        answer.Integer("job-id", number);
        answer.Text(IppAnswer.Uri, "job-uri", $"ipp://{_address}/ipp/print/{number}");
        answer.Enum("job-state", completed ? done : pending);
        answer.Text(IppAnswer.Keyword, "job-state-reasons", completed ? "job-completed-successfully" : "job-incoming");
    }

    private void DescribePrinter(IppAnswer answer)
    {
        string[] papers = ["na_letter_8.5x11in", "iso_a4_210x297mm", "na_legal_8.5x14in"];
        answer.Text(IppAnswer.Uri, "printer-uri-supported", $"ipp://{_address}/ipp/print");
        answer.Text(IppAnswer.Keyword, "uri-security-supported", "none");
        answer.Text(IppAnswer.Keyword, "uri-authentication-supported", "none");
        answer.Text(IppAnswer.Name, "printer-name", "Excise print tests");
        answer.Text(IppAnswer.PlainText, "printer-info", "Excise print tests");
        answer.Text(IppAnswer.PlainText, "printer-make-and-model", "Excise Virtual Printer");
        answer.Enum("printer-state", 3);
        answer.Text(IppAnswer.Keyword, "printer-state-reasons", "none");
        answer.Boolean("printer-is-accepting-jobs", true);
        answer.Integer("queued-job-count", 0);
        answer.Text(IppAnswer.Keyword, "ipp-versions-supported", "1.1", "2.0");
        answer.Enum("operations-supported", 2, 4, 5, 6, 8, 9, 0xA, 0xB);
        answer.Text(IppAnswer.Charset, "charset-configured", "utf-8");
        answer.Text(IppAnswer.Charset, "charset-supported", "utf-8");
        answer.Text(IppAnswer.Language, "natural-language-configured", "en");
        answer.Text(IppAnswer.Language, "generated-natural-language-supported", "en");
        answer.Text(IppAnswer.MimeType, "document-format-default", "application/pdf");
        answer.Text(IppAnswer.MimeType, "document-format-supported", "application/pdf");
        answer.Text(IppAnswer.Keyword, "compression-supported", "none");
        answer.Text(IppAnswer.Keyword, "pdl-override-supported", "attempted");
        answer.Integer("copies-default", 1);
        answer.Range("copies-supported", 1, 99);
        answer.Text(IppAnswer.Keyword, "media-default", papers[0]);
        answer.Text(IppAnswer.Keyword, "media-supported", papers);
        answer.Text(IppAnswer.Keyword, "media-ready", papers);
        foreach (var edge in new[] { "bottom", "left", "right", "top" })
            answer.Integer($"media-{edge}-margin-supported", 635); // a quarter of an inch
        answer.Text(IppAnswer.Keyword, "sides-default", "one-sided");
        answer.Text(IppAnswer.Keyword, "sides-supported", "one-sided");
        answer.Boolean("color-supported", true);
        answer.Text(IppAnswer.Keyword, "print-color-mode-default", "color");
        answer.Text(IppAnswer.Keyword, "print-color-mode-supported", "color", "monochrome");
        answer.Enum("print-quality-default", 4);
        answer.Enum("print-quality-supported", 3, 4, 5);
        answer.Resolution("printer-resolution-default", 600);
        answer.Resolution("printer-resolution-supported", 600);
        answer.Text(IppAnswer.Keyword, "job-creation-attributes-supported", "copies", "media", "print-color-mode", "print-quality", "sides");
    }

    /// <summary>The request's settings, one text for each name, and the document that follows them.</summary>
    private static (Dictionary<string, string> Settings, byte[] Document) Read(byte[] request)
    {
        const byte end = 3, firstValue = 0x10, integer = 0x21, enumeration = 0x23;
        var settings = new Dictionary<string, string>(StringComparer.Ordinal);
        var at = 8;
        var name = "";
        while (at < request.Length && request[at] != end)
        {
            var tag = request[at++];
            if (tag < firstValue)
                continue;
            var part = Take();
            if (part.Length > 0)
                name = Encoding.UTF8.GetString(part);
            var value = Take();
            var text = tag is integer or enumeration && value.Length == 4
                ? BinaryPrimitives.ReadInt32BigEndian(value).ToString(System.Globalization.CultureInfo.InvariantCulture)
                : Encoding.UTF8.GetString(value);
            settings[name] = part.Length == 0 && settings.TryGetValue(name, out var earlier) ? $"{earlier} {text}" : text;
        }
        return (settings, request[Math.Min(at + 1, request.Length)..]);

        ReadOnlySpan<byte> Take()
        {
            var length = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(at));
            var bytes = request.AsSpan(at + 2, length);
            at += 2 + length;
            return bytes;
        }
    }

    private sealed class IppAnswer
    {
        internal const byte PlainText = 0x41, Name = 0x42, Keyword = 0x44, Uri = 0x45, Charset = 0x47, Language = 0x48, MimeType = 0x49;
        private const byte IntegerTag = 0x21, BooleanTag = 0x22, EnumTag = 0x23, ResolutionTag = 0x32, RangeTag = 0x33;

        private readonly MemoryStream _bytes = new();

        internal IppAnswer(ReadOnlySpan<byte> version, ReadOnlySpan<byte> requestNumber)
        {
            _bytes.Write(version);
            _bytes.Write([0, 0]); // successful-ok
            _bytes.Write(requestNumber);
            Group(1);
            Text(Charset, "attributes-charset", "utf-8");
            Text(Language, "attributes-natural-language", "en");
        }

        internal void Group(byte tag) => _bytes.WriteByte(tag);

        internal void Text(byte tag, string name, params string[] values) => Write(tag, name, values.Select(Encoding.UTF8.GetBytes));

        internal void Integer(string name, int value) => Write(IntegerTag, name, [Number(value)]);

        internal void Enum(string name, params int[] values) => Write(EnumTag, name, values.Select(Number));

        internal void Boolean(string name, bool value) => Write(BooleanTag, name, [[value ? (byte)1 : (byte)0]]);

        internal void Range(string name, int from, int to) => Write(RangeTag, name, [[.. Number(from), .. Number(to)]]);

        internal void Resolution(string name, int dotsPerInch) =>
            Write(ResolutionTag, name, [[.. Number(dotsPerInch), .. Number(dotsPerInch), 3]]);

        internal byte[] Finish()
        {
            _bytes.WriteByte(3);
            return _bytes.ToArray();
        }

        private void Write(byte tag, string name, IEnumerable<byte[]> values)
        {
            foreach (var value in values)
            {
                _bytes.WriteByte(tag);
                Counted(Encoding.UTF8.GetBytes(name));
                Counted(value);
                name = ""; // a further value of the same name
            }
        }

        private void Counted(byte[] value)
        {
            _bytes.Write([(byte)(value.Length >> 8), (byte)value.Length]);
            _bytes.Write(value);
        }

        private static byte[] Number(int value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(bytes, value);
            return bytes;
        }
    }
}
