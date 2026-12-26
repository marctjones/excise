using System.Buffers;
using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Excise.Core.Document;
using Excise.Core.Encryption;
using Excise.Core.Primitives;
using Excise.Core.Parsing;
using Excise.Rendering;
using SkiaSharp;

namespace Excise.Pages;

/// <summary>
/// Answers the questions about one PDF. The messages are Rackmac's: docs/PDF.md in github.com/marctjones/rackmac,
/// version 1. Pages count from 0 there, and places are in points from the top left of the page as it shows.
/// </summary>
internal sealed class PageProgram(TextWriter log) : IDisposable
{
    /// <summary>512 MiB: the caller sends files of up to 500 MB.</summary>
    public const int MaxFileBytes = 512 * 1024 * 1024;

    private const int FormatVersion = 1;

    // What the caller takes. It ends the program over an answer beyond one of these.
    private const int MaxPages = 20_000;
    private const double MaxPageSide = 200_000;
    private const int MaxDrawnPixels = 16_000_000;
    private const int MaxCharacters = 2_000_000;
    private const int MaxLinks = 20_000;
    private const int MaxLinkBoxes = 1_000;
    private const int MaxAddressLength = 4_000;
    private const int MaxHeadings = 50_000;
    private const int MaxTitleLength = 500;
    private const double MaxNumber = 1_000_000_000;

    /// <summary>Where a list of links or headings stops, to leave room for its last entry.</summary>
    private const int MaxListBytes = Message.MaxJsonBytes - 1024 * 1024;

    /// <summary>The caller ends the program after 30 seconds. An error before that keeps the file open.</summary>
    private static readonly TimeSpan TimeForAnswer = TimeSpan.FromSeconds(25);

    // 256 MB of drawings in all, and at most half of that for one page.
    private readonly DrawnPages _drawn = new(maxKeptPixels: 64_000_000, maxWholePagePixels: 32_000_000, blockSide: 2048);
    private PdfDocument? _document;
    private bool _opened;

    public Message Answer(Message question)
    {
        try
        {
            using var json = JsonDocument.Parse(question.Json);
            using var time = new CancellationTokenSource(TimeForAnswer);
            var asked = new Question(json.RootElement);
            return asked.Text("ask") switch
            {
                "open" => Open(asked, question),
                "draw" => Draw(asked, time.Token),
                "words" => Words(asked, time.Token),
                "links" => Links(asked),
                "outline" => Outline(),
                _ => Error("unsupported"),
            };
        }
        catch (Exception ex) when (ex is OutOfMemoryException or RenderResourceLimitException or TooLargeException)
        {
            _drawn.Clear();
            return Error("too-large", ex);
        }
#pragma warning disable CA1031 // The boundary of the program: whatever is wrong with one page, the others can still be asked for
        catch (Exception ex)
        {
            return Error("failed", ex);
        }
#pragma warning restore CA1031
    }

    public void Dispose()
    {
        _drawn.Dispose();
        _document?.Dispose();
    }

    private Message Open(Question asked, Message question)
    {
        if (asked.WholeNumber("version") != FormatVersion)
            return Error("unsupported");
        if (question.RestWasTooLarge)
            return Error("too-large");
        if (_opened)
            throw new InvalidDataException("A file is already open.");
        _opened = true;

        List<(double Width, double Height)> sizes;
        try
        {
            _document = PdfDocument.Open(question.Rest, new PdfOpenOptions { UserPassword = asked.TextOrNull("password") });
            if (_document.PageCount > MaxPages)
                return Error("too-large");
            sizes = PageSizes(_document);
        }
        catch (PdfPasswordException ex)
        {
            return Error("password", ex);
        }
        catch (PdfEncryptionNotSupportedException ex)
        {
            return Error("unsupported", ex);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Error("damaged", ex);
        }

        if (sizes.Count == 0)
            return Error("damaged");
        if (sizes.Exists(size => size.Width >= MaxPageSide || size.Height >= MaxPageSide))
            return Error("too-large");

        return Answer(json =>
        {
            json.WriteStartArray("pages");
            foreach (var (width, height) in sizes)
            {
                json.WriteStartArray();
                json.WriteNumberValue(width);
                json.WriteNumberValue(height);
                json.WriteEndArray();
            }
            json.WriteEndArray();
            json.WriteString("program", $"excise {Version}");

            // Said and not enforced: the caller decides what to do about it.
            var allowed = _document.EffectivePermissions;
            json.WriteStartArray("restricted");
            if (!allowed.Allows(DocumentAction.Extract))
                json.WriteStringValue("copy");
            if (!allowed.Allows(DocumentAction.Print))
                json.WriteStringValue("print");
            json.WriteEndArray();
            WriteLabels(json);
            json.WriteBoolean("turns", true);
        });
    }

    private void WriteLabels(Utf8JsonWriter json)
    {
        try
        {
            var labels = new string[Document.PageCount];
            var any = false;
            for (var number = 1; number <= Document.PageCount; number++)
            {
                var label = Document.GetPageLabel(number);
                if (string.IsNullOrEmpty(label))
                {
                    labels[number - 1] = "";
                    continue;
                }
                any = true;
                labels[number - 1] = label.Length > 100 ? label[..100] : label;
            }
            if (!any)
                return;

            json.WriteStartArray("labels");
            foreach (var label in labels)
                json.WriteStringValue(label);
            json.WriteEndArray();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log("labels", ex);
        }
    }

    private Message Draw(Question asked, CancellationToken cancellationToken)
    {
        var page = Page(asked);
        if (Turn(asked) is not { } turn)
            return Error("unsupported");
        var scale = asked.Number("scale");
        int x = asked.WholeNumber("x"), y = asked.WholeNumber("y");
        int width = asked.WholeNumber("width"), height = asked.WholeNumber("height");
        if (scale <= 0 || width <= 0 || height <= 0)
            throw new InvalidDataException("There is nothing to draw.");
        if ((long)width * height > MaxDrawnPixels || (long)x + width > int.MaxValue || (long)y + height > int.MaxValue)
            return Error("too-large");

        var pixels = _drawn.Draw(page, scale * page.UserUnit, SKRectI.Create(x, y, width, height), cancellationToken, turn);
        return new Message("{}"u8.ToArray(), pixels);
    }

    private Message Words(Question asked, CancellationToken cancellationToken)
    {
        var page = Page(asked);
        if (Turn(asked) is not { } turn)
            return Error("unsupported");
        var (text, positions) = page.GetTextWithPositions(onlyAsShown: true, cancellationToken);
        if (positions.Count > MaxCharacters)
            return Error("too-large");

        // EnumerateRunes gives U+FFFD for half of a surrogate pair, which has no place in UTF-8.
        var characters = new StringBuilder(text.Length);
        var places = new byte[positions.Count * 4 * sizeof(float)];
        var count = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            characters.Append(rune.ToString());
            if (positions[count] is { } position && Shown(page, position, turn) is { } box)
            {
                var place = places.AsSpan(count * 4 * sizeof(float));
                BinaryPrimitives.WriteSingleLittleEndian(place, (float)box.Left);
                BinaryPrimitives.WriteSingleLittleEndian(place[4..], (float)box.Top);
                BinaryPrimitives.WriteSingleLittleEndian(place[8..], (float)box.Right);
                BinaryPrimitives.WriteSingleLittleEndian(place[12..], (float)box.Bottom);
            }
            count++;
        }
        if (count != positions.Count)
            throw new InvalidOperationException($"{count} characters have {positions.Count} positions.");

        return Answer(json => json.WriteString("text", characters.ToString()), places);
    }

    private Message Links(Question asked)
    {
        var page = Page(asked);
        if (Turn(asked) is not { } turn)
            return Error("unsupported");
        return Answer(json =>
        {
            json.WriteStartArray("links");
            var count = 0;
            foreach (var link in page.GetLinks())
            {
                var boxes = link.Boxes.Select(box => Shown(page, box, turn)).OfType<Box>().Take(MaxLinkBoxes).ToList();
                if (boxes.Count == 0)
                    continue;
                if (++count > MaxLinks || json.BytesCommitted + json.BytesPending > MaxListBytes)
                    break;

                json.WriteStartObject();
                json.WriteStartArray("boxes");
                foreach (var box in boxes)
                {
                    json.WriteStartArray();
                    json.WriteNumberValue(box.Left);
                    json.WriteNumberValue(box.Top);
                    json.WriteNumberValue(box.Right);
                    json.WriteNumberValue(box.Bottom);
                    json.WriteEndArray();
                }
                json.WriteEndArray();
                if (link.Kind == PdfLinkKind.InternalDestination)
                    WriteDestination(json, link.DestinationPage, link.DestinationLeft, link.DestinationTop);
                else if (link.Address is { Length: <= MaxAddressLength } address)
                    json.WriteString("address", ProperUnicode(address));
                json.WriteEndObject();
            }
            json.WriteEndArray();
        });
    }

    private Message Outline()
    {
        var document = Document;
        return Answer(json =>
        {
            json.WriteStartArray("outline");
            var count = 0;
            foreach (var (heading, level) in InOrder(PdfOutlineParser.Parse(document), level: 1))
            {
                if (++count > MaxHeadings || json.BytesCommitted + json.BytesPending > MaxListBytes)
                    break;

                json.WriteStartObject();
                json.WriteNumber("level", level);
                var title = heading.Title.Length > MaxTitleLength ? heading.Title[..MaxTitleLength] : heading.Title;
                json.WriteString("title", ProperUnicode(title));
                if (heading.PageNumber is { } page)
                    WriteDestination(json, page, heading.DestinationLeft, heading.DestinationTop);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        });

        static IEnumerable<(PdfOutlineItem Heading, int Level)> InOrder(IEnumerable<PdfOutlineItem> headings, int level) =>
            headings.SelectMany(heading => InOrder(heading.Children, level + 1).Prepend((heading, level)));
    }

    private void WriteDestination(Utf8JsonWriter json, int pageNumber, double? left, double? top)
    {
        json.WriteNumber("page", pageNumber - 1);
        if (left == null && top == null)
            return;

        // On a page turned by a quarter, how far down is the destination's x, and on any other its y.
        var page = Document.GetPage(pageNumber);
        if ((page.Rotation is 90 or 270 ? left : top) == null)
            return;
        var (x, y) = (left ?? page.EffectiveCropBox.Left, top ?? page.EffectiveCropBox.Top);
        if (Shown(page, new PdfRectangle(x, y, x, y)) is { } place)
            json.WriteNumber("top", place.Top);
    }

    private PdfDocument Document => _document ?? throw new InvalidDataException("No file is open.");

    private PdfPage Page(Question asked)
    {
        var page = asked.WholeNumber("page");
        return page >= 0 && page < Document.PageCount
            ? Document.GetPage(page + 1)
            : throw new InvalidDataException($"There is no page {page}.");
    }

    private List<(double Width, double Height)> PageSizes(PdfDocument document)
    {
        var sizes = new List<(double, double)>(document.PageCount);
        for (var number = 1; number <= document.PageCount; number++)
        {
            try
            {
                var page = document.GetPage(number);
                sizes.Add((page.VisualWidth * page.UserUnit, page.VisualHeight * page.UserUnit));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Its place is kept, so that the pages after it keep their numbers. Drawing it says "failed".
                Log($"page {number}", ex);
                sizes.Add((612, 792));
            }
        }
        return sizes;
    }

    private readonly record struct Box(double Left, double Top, double Right, double Bottom);

    /// <summary>A place in the page's own space as the caller counts it. Null when its numbers are no place.</summary>
    private static Box? Shown(PdfPage page, PdfRectangle place, int turn = 0)
    {
        if (!double.IsFinite(place.Left + place.Bottom + place.Right + place.Top))
            return null;

        var shown = PdfCoordinateMapper.ToVisualPoints(page, PdfPageRect.FromContentPoints(page.PageNumber, place));
        var box = new Box(shown.X * page.UserUnit, shown.Y * page.UserUnit, shown.Right * page.UserUnit, shown.Y2 * page.UserUnit);
        box = TurnBox(box, turn, page.VisualWidth * page.UserUnit, page.VisualHeight * page.UserUnit);
        return Math.Min(box.Left, box.Top) > -MaxNumber && Math.Max(box.Right, box.Bottom) < MaxNumber ? box : null;
    }

    /// <summary>A box on the page as the file shows it, moved onto the page after an extra clockwise turn.</summary>
    private static Box TurnBox(Box box, int turn, double width, double height) => turn switch
    {
        90 => new Box(height - box.Bottom, box.Left, height - box.Top, box.Right),
        180 => new Box(width - box.Right, height - box.Bottom, width - box.Left, height - box.Top),
        270 => new Box(box.Top, width - box.Right, box.Bottom, width - box.Left),
        _ => box,
    };

    /// <summary>The extra turn, or null when the question asks for one the messages do not have.</summary>
    private static int? Turn(Question asked)
    {
        if (!asked.Has("turn"))
            return 0;
        var turn = asked.WholeNumber("turn");
        return turn is 0 or 90 or 180 or 270 ? turn : null;
    }

    private static string ProperUnicode(string text) => string.Concat(text.EnumerateRunes());

    private static string Version { get; } = typeof(PageProgram).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    private static Message Answer(Action<Utf8JsonWriter> write, byte[]? rest = null)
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

    private Message Error(string error, Exception? why = null)
    {
        Log(error, why);
        return Answer(json => json.WriteString("error", error));
    }

    private void Log(string what, Exception? why)
    {
        if (why != null)
            log.WriteLine($"{what}: {why.GetType().Name}: {why.Message}");
    }

    private sealed class TooLargeException(string message) : Exception(message);

    /// <summary>The names in a question. One that is missing or is something else is a wrong question.</summary>
    private readonly struct Question(JsonElement json)
    {
        public string Text(string name) => Value(name) is { ValueKind: JsonValueKind.String } value
            ? value.GetString()!
            : throw Wrong(name);

        public string? TextOrNull(string name) =>
            Value(name) is null or { ValueKind: JsonValueKind.Null } ? null : Text(name);

        public double Number(string name) =>
            Value(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetDouble(out var number) && double.IsFinite(number)
                ? number
                : throw Wrong(name);

        public int WholeNumber(string name) =>
            Value(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number)
                ? number
                : throw Wrong(name);

        public bool Has(string name) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null;

        private JsonElement? Value(string name) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var value) ? value : null;

        private static InvalidDataException Wrong(string name) => new($"The question has no proper \"{name}\".");
    }
}
