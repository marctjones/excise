using System.Xml.Linq;
using Excise.Formats.Shared;

namespace Excise.Formats.Ofd;

/// <summary>A resource, and the file and folder its own locations are relative to.</summary>
internal sealed record OfdResource(XElement Element, string Part, string Folder);

/// <summary>The fonts, pictures, colour spaces and other resources a page can use, by number.</summary>
internal sealed class OfdResources(OfdResources? parent)
{
    private readonly Dictionary<(string Kind, string Id), OfdResource> _entries = [];

    /// <param name="package">The package.</param>
    /// <param name="part">The resource file.</param>
    /// <param name="folder">The document's folder.</param>
    public void Add(OfdPackage package, string part, string folder)
    {
        var root = package.ReadXml(part);
        var home = part[..(part.LastIndexOf('/') + 1)];
        if (root.Text("BaseLoc") is { } location && ZipPackage.Resolve(home, location) is { } resolved)
            home = resolved + "/";
        foreach (var resource in root.Elements().SelectMany(group => group.Elements()))
        {
            if (resource.Text("ID") is { } id)
                _entries.TryAdd((resource.Name.LocalName, id), new OfdResource(resource, home, folder));
        }
    }

    /// <param name="kind">The element: "Font", "MultiMedia", "DrawParam", "ColorSpace" or "CompositeGraphicUnit".</param>
    /// <param name="id">Its number.</param>
    public OfdResource? Find(string kind, string? id)
    {
        if (id == null)
            return null;
        for (var scope = this; scope != null; scope = scope.Parent)
        {
            if (scope._entries.TryGetValue((kind, id), out var found))
                return found;
        }
        return null;
    }

    private OfdResources? Parent { get; } = parent;
}

/// <summary>
/// How an object is drawn: what it says itself, then its drawing parameters and the ones those are based
/// on, then its layer's.
/// </summary>
internal sealed class OfdStyle
{
    private const int MaxChain = 32;

    private readonly List<XElement> _sources = [];

    public OfdResources Resources { get; }

    /// <param name="element">The object, or a layer or group, of which only the drawing parameters count.</param>
    /// <param name="outer">The style around it.</param>
    /// <param name="resources">The resources it can use.</param>
    public OfdStyle(XElement element, OfdStyle? outer, OfdResources resources)
    {
        Resources = resources;
        if (element.Name.LocalName is "PathObject" or "TextObject")
            _sources.Add(element);
        var id = element.Text("DrawParam");
        for (var i = 0; i < MaxChain && resources.Find("DrawParam", id) is { } parameters; i++)
        {
            _sources.Add(parameters.Element);
            id = parameters.Element.Text("Relative");
        }
        if (outer != null)
            _sources.AddRange(outer._sources);
    }

    public string? Text(string name)
    {
        foreach (var source in _sources)
        {
            if (source.Text(name) is { } text)
                return text;
        }
        return null;
    }

    public double Number(string name, double otherwise) => MarkupNumbers.Read(Text(name)) ?? otherwise;

    /// <summary>The FillColor or StrokeColor.</summary>
    public XElement? Color(string name)
    {
        foreach (var source in _sources)
        {
            if (source.Child(name) is { } color)
                return color;
        }
        return null;
    }
}
