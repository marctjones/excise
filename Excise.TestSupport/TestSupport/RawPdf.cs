using System.Globalization;
using System.Text;

namespace Excise.TestSupport;

/// <summary>
/// Writes a PDF object by object, so that a test can build files no ordinary writer makes. It starts as a
/// valid one-page document: 1 catalog, 2 page tree, 3 page, 5 content, 6 font. Text is Latin-1, so one
/// character is one byte. <see cref="FromObjects(IEnumerable{string}, string, string, int)"/> writes a file from
/// its objects alone.
/// </summary>
internal sealed class RawPdf
{
    private readonly SortedDictionary<int, byte[]> _objects = [];
    private readonly Dictionary<int, (int Stream, int Index)> _inObjectStream = [];

    public RawPdf(string text = "Ordinary page text")
    {
        Set(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Set(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        Set(3, Page());
        SetStream(5, "", ShowText(text));
        Set(6, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
    }

    /// <summary>More entries for the trailer.</summary>
    public string Trailer { get; set; } = "";

    /// <summary>The version in the header. A document from 1.5 on is saved with object streams.</summary>
    public string Version { get; set; } = "1.7";

    /// <summary>A file of <paramref name="objects"/>, numbered from 1.</summary>
    public static byte[] FromObjects(IEnumerable<string> objects, string trailer = "", string version = "1.7", int root = 1) =>
        FromObjects(objects.Select(Latin1), trailer, version, root);

    /// <inheritdoc cref="FromObjects(IEnumerable{string}, string, string, int)"/>
    public static byte[] FromObjects(IEnumerable<byte[]> objects, string trailer = "", string version = "1.7", int root = 1)
    {
        var pdf = Empty(trailer, version, root);
        foreach (var body in objects)
            pdf._objects[pdf._objects.Count + 1] = body;
        return pdf.Build();
    }

    /// <summary>A file of objects that aren't numbered in a row, or aren't in order.</summary>
    public static byte[] FromObjects(IEnumerable<(int Number, string Body)> objects, string trailer = "", string version = "1.7", int root = 1)
    {
        var pdf = Empty(trailer, version, root);
        foreach (var (number, body) in objects)
            pdf._objects.Add(number, Latin1(body));
        return pdf.Build();
    }

    /// <summary>The body of a stream object, with its length.</summary>
    public static string Stream(string data, string entries = "") =>
        $"<< {entries} /Length {data.Length} >>\nstream\n{data}\nendstream";

    /// <inheritdoc cref="Stream(string, string)"/>
    public static string Stream(byte[] data, string entries = "") => Stream(Text(data), entries);

    /// <summary>Bytes as text, for the body of an object.</summary>
    public static string Text(byte[] data) => Encoding.Latin1.GetString(data);

    /// <summary>The number of the catalog.</summary>
    public int Root { get; set; } = 1;

    public static byte[] Latin1(string text) => Encoding.Latin1.GetBytes(text);

    public static string ShowText(string text, int y = 720) => $"BT /F1 12 Tf 72 {y} Td ({text}) Tj ET";

    public static string Page(string entries = "", string resources = "", string contents = "5 0 R") =>
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
        + $"/Resources << /Font << /F1 6 0 R >> {resources} >> /Contents {contents} {entries} >>";

    public void Set(int number, string body) => _objects[number] = Latin1(body);

    public void Remove(int number) => _objects.Remove(number);

    public void SetStream(int number, string entries, string data) => SetStream(number, entries, Latin1(data));

    public void SetStream(int number, string entries, byte[] data) =>
        Set(number, Stream(data, entries));

    /// <summary>An object stream (7.5.7) that holds <paramref name="members"/>.</summary>
    public void SetObjectStream(int number, string entries, params (int Number, string Body)[] members)
    {
        var index = new StringBuilder();
        var bodies = new StringBuilder();
        for (var i = 0; i < members.Length; i++)
        {
            index.Append(CultureInfo.InvariantCulture, $"{members[i].Number} {bodies.Length} ");
            bodies.Append(members[i].Body).Append('\n');
            _inObjectStream[members[i].Number] = (number, i);
        }
        SetStream(number, $"/Type /ObjStm /N {members.Length} /First {index.Length} {entries}", $"{index}{bodies}");
    }

    /// <summary>An object stream with the given data, whatever it is, said to hold <paramref name="members"/>.</summary>
    public void SetObjectStreamData(int number, string entries, byte[] data, params int[] members)
    {
        for (var i = 0; i < members.Length; i++)
            _inObjectStream[members[i]] = (number, i);
        SetStream(number, entries, data);
    }

    /// <summary>Make the file table say that an object is inside an object stream, whatever is true.</summary>
    public void ClaimInsideObjectStream(int number, int stream) => _inObjectStream[number] = (stream, 0);

    /// <summary>The file, with a table (7.5.4), or a table in a stream (7.5.8) when it uses object streams.</summary>
    public byte[] Build()
    {
        using var file = new MemoryStream();
        file.Write(Latin1($"%PDF-{Version}\n%\u00e2\u00e3\u00cf\u00d3\n"));
        var offsets = new Dictionary<int, long>();
        foreach (var (number, body) in _objects)
        {
            offsets[number] = file.Position;
            WriteObject(file, number, body);
        }

        var table = file.Position;
        var size = Math.Max(_objects.Keys.Max(), _inObjectStream.Keys.DefaultIfEmpty().Max()) + 1;
        if (_inObjectStream.Count == 0)
        {
            var rows = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"xref\n0 {size}\n0000000000 65535 f \n"));
            for (var number = 1; number < size; number++)
                rows.Append(offsets.TryGetValue(number, out var at)
                    ? string.Create(CultureInfo.InvariantCulture, $"{at:D10} 00000 n \n")
                    : "0000000000 65535 f \n");
            file.Write(Latin1(rows.ToString()));
            file.Write(Latin1($"trailer\n<< /Size {size} /Root {Root} 0 R {Trailer} >>\n"));
        }
        else
        {
            offsets[size] = table;
            using var rows = new MemoryStream();
            for (var number = 0; number <= size; number++)
            {
                var (type, second, third) = _inObjectStream.TryGetValue(number, out var inside) ? (2, inside.Stream, inside.Index)
                    : offsets.TryGetValue(number, out var at) ? (1, (int)at, 0) : (0, 0, 0);
                rows.Write([(byte)type, (byte)(second >> 24), (byte)(second >> 16), (byte)(second >> 8), (byte)second, (byte)third]);
            }
            var data = rows.ToArray();
            WriteObject(file, size,
                [.. Latin1($"<< /Type /XRef /W [1 4 1] /Size {size + 1} /Root {Root} 0 R {Trailer} /Length {data.Length} >>\nstream\n"),
                 .. data, .. Latin1("\nendstream")]);
        }
        file.Write(Latin1($"startxref\n{table}\n%%EOF\n"));
        return file.ToArray();
    }

    private static RawPdf Empty(string trailer, string version, int root)
    {
        var pdf = new RawPdf { Trailer = trailer, Version = version, Root = root };
        pdf._objects.Clear();
        return pdf;
    }

    private static void WriteObject(Stream file, int number, byte[] body)
    {
        file.Write(Latin1($"{number} 0 obj\n"));
        file.Write(body);
        file.Write(Latin1("\nendobj\n"));
    }
}
