using System.Collections.Concurrent;
using System.Text;
using Excise.Formats.DjVu.Coding;
using Excise.Formats.DjVu.Mask;

namespace Excise.Formats.DjVu;

/// <summary>A DjVu file: one page, or a multipage document in one file or in several.</summary>
public sealed class DjVuDocument
{
    private static ReadOnlySpan<byte> Magic => "AT&T"u8;

    private readonly ReadOnlyMemory<byte> _data;
    private readonly DjVuDirectory? _directory;
    private readonly Func<string, byte[]?>? _loadComponent;
    private readonly ConcurrentDictionary<string, Lazy<DjVuChunk?>> _components = new(StringComparer.Ordinal);

    // Shared dictionaries by where their data starts. Every page of a scanned book may use the same one.
    private readonly ConcurrentDictionary<ReadOnlyMemory<byte>, Lazy<ShapeImage>> _shapes = new();

    private DjVuDocument(ReadOnlyMemory<byte> data, Func<string, byte[]?>? loadComponent)
    {
        _data = data;
        _loadComponent = loadComponent;
        var root = ReadRoot(data) ?? throw new DjVuFormatException("This is not a DjVu file.");
        switch (root.FormType)
        {
            case "DJVU":
                Pages = [new DjVuPage(this, new DjVuComponent("", "", "", ComponentKind.Page, 0), root)];
                break;
            case "PM44" or "BM44":
                Pages = [DjVuPage.OfPicture(this, root)];
                break;
            case "DJVM":
                var chunks = root.Children().ToList();
                var directory = chunks.Find(chunk => chunk.Id == "DIRM");
                if (directory.Id == null)
                    throw new DjVuFormatException("The DjVu file has no list of its pages.");
                _directory = DjVuDirectory.Read(directory.Data);
                Pages = ReadPages(_directory);
                if (chunks.Find(chunk => chunk.Id == "NAVM") is { Id: not null } outline)
                    Bookmarks = ReadBookmarks(outline.Data);
                break;
            default:
                throw new DjVuFormatException("This DjVu file has no pages.");
        }
    }

    public IReadOnlyList<DjVuPage> Pages { get; }

    public IReadOnlyList<DjVuBookmark> Bookmarks { get; } = [];

    /// <summary>Whether the file starts like a DjVu file.</summary>
    public static bool IsDjVu(ReadOnlySpan<byte> start) => start.StartsWith(Magic) && start[Magic.Length..].StartsWith("FORM"u8);

    /// <param name="data">The file. It is read as pages are decoded, so it must not change.</param>
    /// <param name="loadComponent">
    /// Reads another file of a document that is spread over several, given its name. The name comes from the
    /// file, so the caller must not let it reach outside the document's folder. Returns null when there is none.
    /// </param>
    /// <exception cref="DjVuFormatException">The file is not a DjVu file, is damaged or is too large.</exception>
    public static DjVuDocument Open(ReadOnlyMemory<byte> data, Func<string, byte[]?>? loadComponent = null) =>
        new(data, loadComponent);

    /// <summary>The page a bookmark's or link's address leads to, from 0; null when it is elsewhere or missing.</summary>
    /// <param name="url">The address.</param>
    /// <param name="from">The page it is on, from which "#+1" and "#-1" count.</param>
    public int? FindPage(string url, int from = 0)
    {
        if (!url.StartsWith('#'))
            return null;
        var name = url[1..];
        for (var i = 0; i < Pages.Count; i++)
        {
            if (Pages[i].Id == name)
                return i;
        }
        if (!int.TryParse(name, System.Globalization.CultureInfo.InvariantCulture, out var number))
            return null;
        var page = name[0] is '+' or '-' ? from + (long)number : (long)number - 1;
        return page >= 0 && page < Pages.Count ? (int)page : null;
    }

    /// <summary>The outline, or none when it is damaged: the pages can be read without it.</summary>
    private static IReadOnlyList<DjVuBookmark> ReadBookmarks(ReadOnlyMemory<byte> data)
    {
        try
        {
            return DjVuBookmark.ReadAll(BzzDecoder.Decode(data));
        }
        catch (DjVuFormatException)
        {
            return [];
        }
    }

    private List<DjVuPage> ReadPages(DjVuDirectory directory)
    {
        var pages = new List<DjVuPage>();
        foreach (var component in directory.Components)
        {
            if (component.Kind != ComponentKind.Page)
                continue;
            var form = ReadComponent(component)
                ?? throw new DjVuFormatException($"Page {pages.Count + 1} of the DjVu document is missing.");
            pages.Add(new DjVuPage(this, component, form));
        }
        return pages.Count > 0 ? pages : throw new DjVuFormatException("This DjVu file has no pages.");
    }

    private DjVuChunk? ReadComponent(DjVuComponent component) =>
        _components.GetOrAdd(component.Id, _ => new Lazy<DjVuChunk?>(() =>
        {
            var chunk = _directory!.IsBundled
                ? DjVuChunk.Read(_data, component.Offset)
                : _loadComponent?.Invoke(component.Name) is { } file ? ReadRoot(file) : null;
            return chunk is { Id: "FORM" } ? chunk : null;
        })).Value;

    /// <summary>
    /// A component that a page includes. One page of a document in several files, opened by itself, has no
    /// directory, and names the file beside it.
    /// </summary>
    private DjVuChunk? ReadIncluded(string id)
    {
        if (_directory != null)
            return _directory.Components.FirstOrDefault(component => component.Id == id) is { } component ? ReadComponent(component) : null;
        return _components.GetOrAdd(id, name => new Lazy<DjVuChunk?>(
            () => _loadComponent?.Invoke(name) is { } file ? ReadRoot(file) : null)).Value;
    }

    private static DjVuChunk? ReadRoot(ReadOnlyMemory<byte> file)
    {
        var chunk = DjVuChunk.Read(file, file.Span.StartsWith(Magic) ? Magic.Length : 0);
        return chunk is { Id: "FORM" } ? chunk : null;
    }

    /// <summary>The chunks of a page or shared component, with those of the components it includes in their place (7.2.2).</summary>
    internal List<DjVuChunk> WithIncluded(DjVuChunk form)
    {
        var chunks = new List<DjVuChunk>();
        Collect(form, chunks, [], 0);
        return chunks;
    }

    private void Collect(DjVuChunk form, List<DjVuChunk> chunks, HashSet<string> included, int depth)
    {
        foreach (var chunk in form.Children())
        {
            if (chunk.Id != "INCL")
            {
                chunks.Add(chunk);
                continue;
            }
            var id = Encoding.UTF8.GetString(chunk.Data.Span).TrimEnd('\0', '\n', '\r', ' ');
            // Each is included once, so components that include each other come to an end.
            if (depth < DjVuLimits.Depth && included.Add(id) && ReadIncluded(id) is { } shared)
                Collect(shared, chunks, included, depth + 1);
        }
    }

    /// <summary>The shared shapes among a page's chunks. A dictionary may itself need the one before it.</summary>
    internal ShapeImage? SharedShapes(IReadOnlyList<DjVuChunk> chunks)
    {
        ShapeImage? shapes = null;
        foreach (var chunk in chunks)
        {
            if (chunk.Id != "Djbz")
                continue;
            var before = shapes;
            shapes = _shapes.GetOrAdd(chunk.Data, data => new Lazy<ShapeImage>(() => ShapeImage.Decode(data, () => before))).Value;
        }
        return shapes;
    }
}
