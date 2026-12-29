using System.Buffers;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using Excise.Core.Document;
using Excise.Rendering;

namespace Excise.Pages;

/// <summary>
/// Answers the questions about one PDF. The messages are Rackmac's: docs/PDF.md in github.com/marctjones/rackmac,
/// version 1. Pages count from 0 there, and places are in points from the top left of the page as it shows.
/// Each question has an owner; this type dispatches, holds the open file, and
/// writes the JSON answer and the error.
/// </summary>
internal sealed class PageProgram(TextWriter log) : IDisposable
{
    /// <summary>512 MiB: the caller sends files of up to 500 MB.</summary>
    public const int MaxFileBytes = 512 * 1024 * 1024;

    internal const int FormatVersion = 1;

    // What the caller takes. It ends the program over an answer beyond one of these.
    internal const int MaxPages = 20_000;
    internal const double MaxPageSide = 200_000;
    internal const int MaxDrawnPixels = 16_000_000;
    internal const int MaxCharacters = 2_000_000;
    internal const int MaxLinks = 20_000;
    internal const int MaxLinkBoxes = 1_000;
    internal const int MaxAddressLength = 4_000;
    internal const int MaxHeadings = 50_000;
    internal const int MaxTitleLength = 500;
    internal const int MaxLabelLength = 100;
    internal const int MaxMissingFonts = 100;
    internal const int MaxFontNameLength = 200;
    internal const int MaxMarks = 20_000;
    internal const int MaxMarkNameLength = 100;
    internal const int MaxTextLength = 100_000;
    internal const int MaxChanges = 10_000;
    internal const int MaxSavedBytes = 1024 * 1024 * 1024;
    internal const double MaxNumber = 1_000_000_000;

    /// <summary>Where a list of links or headings stops, to leave room for its last entry.</summary>
    internal const int MaxListBytes = Message.MaxJsonBytes - 1024 * 1024;

    /// <summary>The caller ends the program after 30 seconds. An error before that keeps the file open.</summary>
    private static readonly TimeSpan TimeForAnswer = TimeSpan.FromSeconds(25);

    // 256 MB of drawings in all, and at most half of that for one page.
    internal DrawnPages Drawn { get; } = new(maxKeptPixels: 64_000_000, maxWholePagePixels: 32_000_000, blockSide: 2048);
    internal OpenedFile? FileOrNull { get; set; }
    internal bool Opened { get; set; }

    private readonly HashSet<string> _loggedFonts = [];

    public Message Answer(Message question)
    {
        try
        {
            using var json = JsonDocument.Parse(question.Json);
            using var time = new CancellationTokenSource(TimeForAnswer);
            var asked = new PageQuestion(json.RootElement);
            return asked.Text("ask") switch
            {
                "open" => PageOpen.Answer(this, asked, question),
                "draw" => PageDraw.Answer(this, asked, time.Token),
                "words" => PageWords.Answer(this, asked, time.Token),
                "links" => PageLinks.Answer(this, asked),
                "outline" => PageOutline.Answer(this),
                "marks" => PageMarks.Answer(this, asked),
                "change" => PageChange.Answer(this, asked),
                "save" => PageSave.Answer(this, asked),
                _ => Fail("unsupported"),
            };
        }
        catch (Exception ex) when (ex is OutOfMemoryException or RenderResourceLimitException or TooLargeException)
        {
            Drawn.Clear();
            return Fail("too-large", ex);
        }
#pragma warning disable CA1031 // The boundary of the program: whatever is wrong with one page, the others can still be asked for
        catch (Exception ex)
        {
            return Fail("failed", ex);
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        Drawn.Dispose();
        FileOrNull?.Dispose();
    }

    internal OpenedFile File => FileOrNull ?? throw new InvalidDataException("No file is open.");

    /// <summary>The file with the changes that hold now.</summary>
    internal PdfDocument Document => File.Document;

    internal PdfPage Page(PageQuestion asked)
    {
        var page = asked.WholeNumber("page");
        return page >= 0 && page < Document.PageCount
            ? Document.GetPage(page + 1)
            : throw new InvalidDataException($"There is no page {page}.");
    }

    internal static string Version { get; } = typeof(PageProgram).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    internal static Message Ok(Action<Utf8JsonWriter> write, byte[]? rest = null)
    {
        var buffer = new ArrayBufferWriter<byte>();
        // Nobody reads this as a web page, so letters stay letters, which is shorter.
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            write(json);
            json.WriteEndObject();
        }
        return buffer.WrittenCount <= Message.MaxJsonBytes
            ? new Message(buffer.WrittenMemory, rest ?? [])
            : throw new TooLargeException($"The answer would be {buffer.WrittenCount} bytes of JSON.");
    }

    internal Message Fail(string error, Exception? why = null)
    {
        Log(error, why);
        return Ok(json => json.WriteString("error", error));
    }

    internal void Log(string what, Exception? why)
    {
        if (why != null)
            log.WriteLine($"{what}: {why.GetType().Name}: {why.Message}");
    }

    /// <summary>Says once of each font that its text is left out of the drawings.</summary>
    internal void LogMissingFonts(IEnumerable<string> names)
    {
        foreach (var name in names.Where(_loggedFonts.Add))
            log.WriteLine($"missing-font: {string.Concat(name.Where(c => !char.IsControl(c)))}");
    }

    internal sealed class TooLargeException(string message) : Exception(message);
}
