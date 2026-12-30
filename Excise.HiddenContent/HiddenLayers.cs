using Excise.Content.Layers;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.HiddenContent;

/// <summary>A layer, or a set of layers, that is off on screen, with the content seen in it so far.</summary>
internal sealed class HiddenLayer(string name, bool prints)
{
    public string Name { get; } = name;

    /// <summary>The file turns it on for printing.</summary>
    public bool Prints { get; } = prints;

    public PlaceList Places { get; } = new();
}

/// <summary>The layers of a document that are off, looked up by the <c>/OC</c> entry that names them.</summary>
internal sealed class HiddenLayers(PdfDocument document)
{
    private readonly Dictionary<PdfDictionary, HiddenLayer?> _byEntry = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string, bool), HiddenLayer> _byName = [];
    private HashSet<PdfDictionary>? _printed;

    /// <summary>The layers that are off, in the order content was found in them.</summary>
    public List<HiddenLayer> Found { get; } = [];

    /// <summary>The layer <paramref name="entry"/> puts content in when it is off; null when the content shows.</summary>
    /// <param name="entry">Not resolved: which layers are off is matched by reference.</param>
    public HiddenLayer? Find(PdfObject? entry)
    {
        if (entry == null || document.Resolve(entry) is not PdfDictionary dictionary)
            return null;
        if (_byEntry.TryGetValue(dictionary, out var known))
            return known;

        HiddenLayer? layer = null;
        if (!OptionalContentVisibility.IsVisibleByDefault(document, entry))
        {
            var groups = Groups(dictionary);
            var names = groups.Select(g => (document.Resolve(g.GetOptional("Name") ?? PdfNull.Instance) as PdfString)?.Value)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().ToList();
            var name = names.Count > 0 ? string.Join(", ", names) : Messages.UnnamedLayer;
            // Two layers of one name are one row: a reader cannot tell them apart.
            var key = (name, groups.Any(IsPrinted));
            if (!_byName.TryGetValue(key, out layer))
            {
                _byName[key] = layer = new HiddenLayer(name, key.Item2);
                Found.Add(layer);
            }
        }
        _byEntry[dictionary] = layer;
        return layer;
    }

    /// <summary>The groups an <c>/OC</c> entry names: itself, or a membership dictionary's <c>/OCGs</c> and <c>/VE</c>.</summary>
    public List<PdfDictionary> Groups(PdfDictionary entry)
    {
        var groups = new List<PdfDictionary>();
        var seen = new HashSet<PdfObject>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<PdfObject>();
        pending.Push(entry);
        while (pending.TryPop(out var item))
        {
            var value = document.Resolve(item);
            if (!seen.Add(value))
                continue;
            switch (value)
            {
                case PdfDictionary group when group.ResolveName(document, "Type") == "OCG":
                    groups.Add(group);
                    break;
                case PdfDictionary other:
                    foreach (var key in (string[])["OC", "VE", "OCGs"])
                        if (other.GetOptional(key) is { } inner)
                            pending.Push(inner);
                    break;
                case PdfArray array:
                    for (var i = array.Count - 1; i >= 0; i--)
                        pending.Push(array[i]);
                    break;
            }
        }
        return groups;
    }

    /// <summary>
    /// ISO 32000-2 §8.11.4.4: a usage application for the Print event turns its groups on or off by their own
    /// <c>/Usage /Print /PrintState</c>.
    /// </summary>
    private bool IsPrinted(PdfDictionary group)
    {
        if (_printed == null)
        {
            _printed = new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance);
            var applications = Entry(Entry(document.Catalog, "OCProperties") as PdfDictionary, "D") is PdfDictionary config
                ? Entry(config, "AS") as PdfArray : null;
            foreach (var item in applications ?? [])
            {
                if (document.Resolve(item) is not PdfDictionary application || application.ResolveName(document, "Event") != "Print"
                    || Entry(application, "Category") is not PdfArray categories
                    || !categories.Any(c => document.Resolve(c) is PdfName { Value: "Print" })
                    || Entry(application, "OCGs") is not PdfArray groups)
                    continue;
                foreach (var member in groups)
                    if (document.Resolve(member) is PdfDictionary printed)
                        _printed.Add(printed);
            }
        }
        return _printed.Contains(group)
            && Entry(Entry(Entry(group, "Usage") as PdfDictionary, "Print") as PdfDictionary, "PrintState") is PdfName { Value: "ON" };
    }

    private PdfObject? Entry(PdfDictionary? dictionary, string key) =>
        dictionary?.GetOptional(key) is { } value ? document.Resolve(value) : null;
}

/// <summary>Places, one per page: more on the same page makes that page's area larger.</summary>
internal sealed class PlaceList
{
    private readonly List<HiddenContentPlace> _places = [];

    public int Count => _places.Count;

    public int? LastPage => _places.Count > 0 ? _places[^1].PageNumber : null;

    public void Add(int page, PdfRectangle area, string? text = null)
    {
        if (_places.Count > 0 && _places[^1].PageNumber == page)
            _places[^1] = new(page, Union(_places[^1].Area ?? area, area), _places[^1].Text);
        else
            _places.Add(new(page, area, text));
    }

    public IReadOnlyList<HiddenContentPlace> ToList() => [.. _places];

    public static PdfRectangle Union(PdfRectangle a, PdfRectangle b) => new(
        Math.Min(a.Left, b.Left), Math.Min(a.Bottom, b.Bottom), Math.Max(a.Right, b.Right), Math.Max(a.Top, b.Top));

    /// <summary>Within about two lines of the block so far.</summary>
    internal static bool IsNear(PdfRectangle block, PdfRectangle cell)
    {
        var reach = 2 * Math.Max(cell.Height, 1);
        return cell.Left <= block.Right + reach && cell.Right >= block.Left - reach
            && cell.Bottom <= block.Top + reach && cell.Top >= block.Bottom - reach;
    }
}
