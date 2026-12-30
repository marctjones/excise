using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Excise.Formats.Shared;

/// <summary>
/// The zip package around an XPS or OFD document: its parts by name, and the relationships between them that
/// XPS uses (Open Packaging Conventions). Parts are only read into memory. No name in the file reaches the disk or
/// the network, and one that points outside the package finds nothing.
/// </summary>
internal sealed class ZipPackage : IDisposable
{
    private readonly Stream _stream;
    private readonly ZipArchive _zip;
    private readonly PackageLimits _limits;
    private readonly Dictionary<string, List<ZipArchiveEntry>> _parts = new(StringComparer.OrdinalIgnoreCase);
    private long _read;

    /// <exception cref="InvalidDataException">The stream is not a zip file.</exception>
    public ZipPackage(Stream stream, PackageLimits limits)
    {
        (_stream, _limits) = (stream, limits);
        _zip = Open(stream);
        if (_zip.Entries.Count > limits.Entries)
            throw new PackageLimitException("it has too many parts");
        var pieces = new Dictionary<string, SortedDictionary<int, (ZipArchiveEntry Entry, bool IsLast)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _zip.Entries)
        {
            var name = Resolve("/", entry.FullName);
            if (name == null)
                continue;
            if (PieceOf(name) is { } piece)
            {
                if (!pieces.TryGetValue(piece.Part, out var list))
                    pieces[piece.Part] = list = [];
                list.TryAdd(piece.Number, (entry, piece.IsLast));
            }
            else
            {
                _parts.TryAdd(name, [entry]);
            }
        }
        foreach (var (part, list) in pieces)
        {
            // Every piece from 0 to the one marked last, or the part is not there.
            var whole = list.Keys.SequenceEqual(Enumerable.Range(0, list.Count)) && list.Values.Last().IsLast;
            if (whole)
                _parts.TryAdd(part, [.. list.Values.Select(p => p.Entry)]);
        }
    }

    /// <summary>
    /// The zip, with readable names. Chinese programs on Windows write names in GB18030 without saying so, and those
    /// are not valid UTF-8.
    /// </summary>
    private static ZipArchive Open(Stream stream)
    {
        var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        if (!zip.Entries.Any(e => e.FullName.Contains('\uFFFD')))
            return zip;
        zip.Dispose();
        stream.Position = 0;
        return new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true, CodePagesEncodingProvider.Instance.GetEncoding("GB18030"));
    }

    public bool Has(string part) => _parts.ContainsKey(part);

    /// <summary>The part's bytes.</summary>
    /// <exception cref="InvalidDataException">There is no such part, or it is damaged.</exception>
    public byte[] Read(string part)
    {
        if (!_parts.TryGetValue(part, out var entries))
            throw new InvalidDataException($"The part {part} is missing.");
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        foreach (var entry in entries)
        {
            using var stream = entry.Open();
            int count;
            // What the zip says about sizes is not trusted: the bytes are counted as they come out.
            while ((count = stream.Read(buffer)) > 0)
            {
                _read += count;
                if (result.Length + count > _limits.PartBytes || _read > _limits.TotalBytes)
                    throw new PackageLimitException("it unpacks to too much data");
                result.Write(buffer, 0, count);
            }
        }
        return result.ToArray();
    }

    /// <summary>The part as XML. A DTD is refused, and nothing outside the part is loaded.</summary>
    /// <exception cref="InvalidDataException">The part is missing or not well formed.</exception>
    public XElement ReadXml(string part) => ParseXml(part, Read(part));

    /// <summary><see cref="ReadXml"/> for a part whose bytes were read, and changed if need be, before.</summary>
    /// <param name="part">Its name, for the message.</param>
    /// <param name="xml">Its bytes.</param>
    /// <param name="isLenient">
    /// Takes characters that XML does not allow, and keeps the spaces between elements: they mean nothing, but a run
    /// of text can be one space.
    /// </param>
    public XElement ParseXml(string part, byte[] xml, bool isLenient = false)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = _limits.XmlCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CheckCharacters = !isLenient,
        };
        try
        {
            using var stream = new MemoryStream(xml, writable: false);
            using var reader = XmlReader.Create(stream, settings);
            return XDocument.Load(reader, isLenient ? LoadOptions.PreserveWhitespace : LoadOptions.None).Root
                ?? throw new InvalidDataException($"The part {part} is empty.");
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The part {part} is not well-formed XML.", ex);
        }
    }

    /// <summary>
    /// The parts <paramref name="source"/> points at with a relationship type that ends in
    /// <paramref name="type"/>; the package itself for "/". XPS and OpenXPS use different namespaces and
    /// the same last word.
    /// </summary>
    public IEnumerable<string> Related(string source, string type)
    {
        var slash = source.LastIndexOf('/');
        var relationships = $"{source[..(slash + 1)]}_rels/{source[(slash + 1)..]}.rels";
        if (!Has(relationships))
            yield break;
        foreach (var relationship in ReadXml(relationships).Elements().Where(e => e.Name.LocalName == "Relationship"))
        {
            if (((string?)relationship.Attribute("Type"))?.EndsWith("/" + type, StringComparison.OrdinalIgnoreCase) == true
                && !string.Equals((string?)relationship.Attribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)
                && Resolve(source, (string?)relationship.Attribute("Target")) is { } target
                && Has(target))
                yield return target;
        }
    }

    /// <summary>
    /// The part name a reference in <paramref name="basePart"/> means, without any fragment: "/a/b.xml".
    /// Null for a reference that is empty or leaves the package.
    /// </summary>
    public static string? Resolve(string basePart, string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
            return null;
        reference = reference.Trim().Replace('\\', '/');
        var fragment = reference.IndexOf('#');
        if (fragment >= 0)
            reference = reference[..fragment];
        var colon = reference.IndexOf(':');
        if (reference.Length == 0 || reference.StartsWith("//", StringComparison.Ordinal)
            || (colon >= 0 && !reference[..colon].Contains('/')))
            return null;

        var path = reference[0] == '/' ? reference : basePart[..(basePart.LastIndexOf('/') + 1)] + reference;
        var segments = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment == ".")
                continue;
            if (segment != "..")
                segments.Add(Uri.UnescapeDataString(segment));
            else if (segments.Count > 0)
                segments.RemoveAt(segments.Count - 1);
            else
                return null;
        }
        return segments.Count == 0 ? null : "/" + string.Join('/', segments);
    }

    /// <summary>A part may be stored in pieces, mixed with those of other parts: "/page.fpage/[0].piece" to "/[4].last.piece".</summary>
    private static (string Part, int Number, bool IsLast)? PieceOf(string name)
    {
        var slash = name.LastIndexOf('/');
        var last = name.AsSpan(slash + 1);
        if (slash <= 0 || !last.StartsWith("[") || !last.EndsWith("].piece", StringComparison.OrdinalIgnoreCase) && !last.EndsWith("].last.piece", StringComparison.OrdinalIgnoreCase))
            return null;
        var number = last[1..last.IndexOf(']')];
        return int.TryParse(number, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? (name[..slash], n, last.EndsWith(".last.piece", StringComparison.OrdinalIgnoreCase))
            : null;
    }

    public void Dispose()
    {
        _zip.Dispose();
        _stream.Dispose();
    }
}
