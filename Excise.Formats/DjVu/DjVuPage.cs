using System.Text;
using Excise.Formats.DjVu.Coding;
using Excise.Formats.DjVu.Color;
using Excise.Formats.DjVu.Mask;

namespace Excise.Formats.DjVu;

/// <summary>
/// A page of a document. Its layers are decoded each time they are asked for, and may be asked for on any thread.
/// </summary>
/// <remarks>
/// A page is a background picture, over which a foreground color or picture is painted where the mask is black.
/// Any of the three may be missing.
/// </remarks>
public sealed class DjVuPage
{
    private readonly DjVuDocument _document;
    private readonly DjVuChunk _form;

    internal DjVuPage(DjVuDocument document, DjVuComponent component, DjVuChunk form)
    {
        _document = document;
        _form = form;
        Id = component.Id;
        Title = component.Title;
        var info = form.Children().FirstOrDefault(chunk => chunk.Id == "INFO");
        Info = DjVuPageInfo.Read(info.Data.Span);
    }

    /// <summary>The name other parts of the document refer to the page by.</summary>
    public string Id { get; }

    /// <summary>The page's label. The same as <see cref="Id"/> when the file gives none.</summary>
    public string Title { get; }

    public DjVuPageInfo Info { get; }

    /// <summary>The black shapes, or null when the page has none or stores them as <see cref="FaxMask"/>.</summary>
    public ShapeImage? DecodeMask()
    {
        var chunks = Chunks();
        return Find(chunks, "Sjbz") is { } data
            ? ShapeImage.Decode(data, () => _document.SharedShapes(chunks))
            : null;
    }

    /// <summary>The Smmr chunk (8.3.15): the mask as fax (T.6) data, with a small header.</summary>
    internal ReadOnlyMemory<byte>? FaxMask => Find(Chunks(), "Smmr");

    /// <summary>The background picture, or null when the page has none or stores it as <see cref="BackgroundJpeg"/>.</summary>
    public ColorImage? DecodeBackground() => DecodeLayer("BG44");

    /// <summary>The background as a JPEG file (8.3.13), if that is how the page stores it.</summary>
    public ReadOnlyMemory<byte>? BackgroundJpeg => Find(Chunks(), "BGjp");

    /// <summary>The picture whose colors the mask's black pixels take, or null.</summary>
    public ColorImage? DecodeForeground() => DecodeLayer("FG44");

    /// <summary>The foreground picture as a JPEG file (8.3.14), if that is how the page stores it.</summary>
    public ReadOnlyMemory<byte>? ForegroundJpeg => Find(Chunks(), "FGjp");

    /// <summary>A color for each shape of the mask, or null.</summary>
    public DjVuPalette? ReadPalette() => Find(Chunks(), "FGbz") is { } data ? DjVuPalette.Read(data) : null;

    /// <summary>The hidden text, or null when the page has none.</summary>
    public DjVuText? ReadText()
    {
        var chunks = Chunks();
        if (Find(chunks, "TXTz") is { } packed)
            return DjVuText.Read(BzzDecoder.Decode(packed));
        return Find(chunks, "TXTa") is { } plain ? DjVuText.Read(plain.Span) : null;
    }

    public IReadOnlyList<DjVuLink> ReadLinks()
    {
        var annotations = new StringBuilder();
        foreach (var chunk in Chunks())
        {
            if (chunk.Id is "ANTa" or "ANTz")
                annotations.Append(Encoding.UTF8.GetString(chunk.Id == "ANTa" ? chunk.Data.Span : BzzDecoder.Decode(chunk.Data)));
        }
        return DjVuLink.ReadAll(annotations.ToString());
    }

    private ColorImage? DecodeLayer(string id)
    {
        var chunks = Chunks().Where(chunk => chunk.Id == id).Select(chunk => chunk.Data).ToList();
        return chunks.Count == 0 ? null : WaveletImage.Decode(chunks);
    }

    private List<DjVuChunk> Chunks() => _document.WithIncluded(_form);

    private static ReadOnlyMemory<byte>? Find(List<DjVuChunk> chunks, string id)
    {
        foreach (var chunk in chunks)
        {
            if (chunk.Id == id)
                return chunk.Data;
        }
        return null;
    }
}
