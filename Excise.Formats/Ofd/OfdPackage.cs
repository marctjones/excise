using System.Buffers.Binary;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>
/// The zip package around an OFD document. Parts are only read into memory. No name in the file reaches
/// the disk or the network, and one that points outside the package finds nothing.
/// </summary>
internal sealed class OfdPackage : IDisposable
{
    /// <summary>The largest file taken into memory because something stands before its zip data.</summary>
    private const int MaxShifted = 512 << 20;

    private readonly ZipPackage _parts;
    private readonly PackageLimits _limits;

    /// <exception cref="InvalidDataException">The stream is not a zip file.</exception>
    public OfdPackage(Stream stream, PackageLimits limits)
    {
        _limits = limits;
        _parts = new ZipPackage(WithoutPrefix(stream), limits);
    }

    /// <summary>GM/T 0099 encrypts the parts and lists them in this one.</summary>
    public bool IsEncrypted => _parts.Has("/Encryptions.xml");

    public bool Has(string part) => _parts.Has(part);

    /// <inheritdoc cref="ZipPackage.Read"/>
    public byte[] Read(string part) => _parts.Read(part);

    /// <summary>
    /// The part a location in <paramref name="basePart"/> means; null when there is none. A location is
    /// relative to the file it stands in, but some programs write one relative to the document's folder
    /// or to the root, so those are tried after it.
    /// </summary>
    /// <param name="basePart">The file the location stands in, or a folder with a slash at its end.</param>
    /// <param name="location">What it says.</param>
    /// <param name="folder">Another folder to look in, with a slash at its end.</param>
    public string? Find(string basePart, string? location, string? folder = null)
    {
        foreach (var start in (ReadOnlySpan<string?>)[basePart, folder, "/"])
        {
            if (start != null && ZipPackage.Resolve(start, location) is { } part && _parts.Has(part))
                return part;
        }
        // "/Pages/Page_0/Content.xml" can mean the document's folder too.
        return folder != null && location?.TrimStart() is ['/', ..] rooted && ZipPackage.Resolve(folder, rooted.TrimStart('/')) is { } inFolder
            && _parts.Has(inFolder) ? inFolder : null;
    }

    /// <summary>The part as XML. A DTD is refused, and nothing outside the part is loaded.</summary>
    /// <exception cref="InvalidDataException">The part is missing or not well formed.</exception>
    public XElement ReadXml(string part)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = _limits.XmlCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CheckCharacters = false,
        };
        try
        {
            using var stream = new MemoryStream(WithoutChineseEncoding(_parts.Read(part)), writable: false);
            using var reader = XmlReader.Create(stream, settings);
            // Spaces between elements mean nothing, but a run of text can be one space.
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace).Root ?? throw new InvalidDataException($"The part {part} is empty.");
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"The part {part} is not well-formed XML.", ex);
        }
    }

    /// <summary>
    /// XML in one of the GB encodings, which .NET's reader does not know, as UTF-8 without its declaration;
    /// other XML as it is. GB18030 contains the older two.
    /// </summary>
    private static byte[] WithoutChineseEncoding(byte[] xml)
    {
        var start = Encoding.Latin1.GetString(xml, 0, Math.Min(xml.Length, 200));
        var end = start.IndexOf("?>", StringComparison.Ordinal);
        if (end < 0 || !start.StartsWith("<?xml", StringComparison.Ordinal))
            return xml;
        var at = start.IndexOf("encoding", 0, end, StringComparison.Ordinal);
        return at >= 0 && start.IndexOf("gb", at, end - at, StringComparison.OrdinalIgnoreCase) >= 0
            ? Encoding.UTF8.GetBytes(CodePagesEncodingProvider.Instance.GetEncoding("GB18030")!.GetString(xml, end + 2, xml.Length - end - 2))
            : xml;
    }

    /// <summary>
    /// The stream from where its zip data starts. A program or a header can stand before it, and then the
    /// offsets in the zip count from its own start.
    /// </summary>
    private static Stream WithoutPrefix(Stream stream)
    {
        const int EndRecord = 22;
        var tail = new byte[(int)Math.Min(stream.Length, EndRecord + ushort.MaxValue)];
        stream.Position = stream.Length - tail.Length;
        stream.ReadExactly(tail);
        stream.Position = 0;
        for (var at = tail.Length - EndRecord; at >= 0; at--)
        {
            if (!tail.AsSpan(at).StartsWith("PK\x05\x06"u8))
                continue;
            long size = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at + 12)), offset = BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at + 16));
            var shift = stream.Length - tail.Length + at - size - offset;
            if (shift <= 0 || offset == uint.MaxValue || stream.Length - shift > MaxShifted)
                return stream;
            var rest = new byte[stream.Length - shift];
            stream.Position = shift;
            stream.ReadExactly(rest);
            return new MemoryStream(rest, writable: false);
        }
        return stream;
    }

    public void Dispose() => _parts.Dispose();
}
