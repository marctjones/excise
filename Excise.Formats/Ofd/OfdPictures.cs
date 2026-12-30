using System.Buffers.Binary;
using System.Xml.Linq;
using Excise.Core.Document;
using Excise.Core.Graphics;
using Excise.Objects;
using Excise.Objects.Filters.Jbig2;
using Excise.Objects.Primitives;
using Excise.Formats.Pictures;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>The pictures of a document, each put in the PDF once.</summary>
internal sealed class OfdPictures(PdfDocument document, OfdPackage package)
{
    private static ReadOnlySpan<byte> Jbig2Header => [0x97, (byte)'J', (byte)'B', (byte)'2', 0x0D, 0x0A, 0x1A, 0x0A];

    private readonly Dictionary<XElement, PdfReference?> _pictures = [];

    /// <summary>The picture with the number <paramref name="id"/>; null when it is missing or cannot be read.</summary>
    public PdfReference? Find(OfdResources resources, string? id)
    {
        if (resources.Find("MultiMedia", id) is not { } resource)
            return null;
        if (_pictures.TryGetValue(resource.Element, out var known))
            return known;
        var picture = package.Find(resource.Part, resource.Element.ChildText("MediaFile"), resource.Folder) is { } part ? Read(package.Read(part), part) : null;
        return _pictures[resource.Element] = picture;
    }

    /// <summary>A picture file in the PDF; null when it cannot be read.</summary>
    public PdfReference? Read(byte[] file, string name)
    {
        try
        {
            var image = file.AsSpan().StartsWith(Jbig2Header) ? ReadJbig2(file) : ImagePages.ReadFirst(file, name).Image;
            return document.GetOrAddDrawnImage(image);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && ex is not PackageLimitException)
        {
            // Shown as a note in its place.
            return null;
        }
    }

    /// <summary>
    /// A JBIG2 file as an image. PDF has the same coding without the file's header and the segments that
    /// end the page and the file (ISO 32000-2, 7.4.7), so it stays as it is.
    /// </summary>
    private static PdfImage ReadJbig2(byte[] file)
    {
        const int EndOfPage = 49, EndOfFile = 51, PageInformation = 48;
        var data = Jbig2StreamNormalizer.NormalizeFileHeader(file);
        using var segments = new MemoryStream();
        int width = 0, height = 0;
        for (var at = 0; at < data.Length;)
        {
            // A segment header (ISO/IEC 14492, 7.2): number, flags, the segments referred to, page, length.
            var number = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at));
            var flags = data[at + 4];
            var next = at + 5;
            var references = data[next] >> 5;
            if (references == 7)
            {
                references = (int)(BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(next)) & 0x1FFFFFFF);
                next = checked(next + 4 + (references + 8) / 8);
            }
            else
            {
                next++;
            }
            next = checked(next + references * (number <= 256 ? 1 : number <= 65536 ? 2 : 4) + ((flags & 0x40) != 0 ? 4 : 1));
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(next));
            next += 4;
            // A length that is not known is the last region's.
            var end = length == uint.MaxValue ? data.Length : (int)Math.Min(data.Length, next + (long)length);
            var type = flags & 0x3F;
            if (type == PageInformation && width == 0)
                (width, height) = (checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(next))), checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(next + 4))));
            if (type is not (EndOfPage or EndOfFile))
                segments.Write(data.AsSpan(at, end - at));
            at = end;
        }
        if (width <= 0 || height <= 0)
            throw new InvalidDataException("The picture has no size.");

        var dictionary = new PdfDictionary();
        dictionary.SetName("Type", "XObject");
        dictionary.SetName("Subtype", "Image");
        dictionary.SetInt("Width", width);
        dictionary.SetInt("Height", height);
        dictionary.SetInt("BitsPerComponent", 1);
        dictionary.SetName("ColorSpace", "DeviceGray");
        dictionary.SetName("Filter", "JBIG2Decode");
        return PdfImage.FromStream(new PdfStream(dictionary, segments.ToArray()), width, height);
    }
}
