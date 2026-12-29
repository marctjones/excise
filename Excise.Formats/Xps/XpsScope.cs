using System.Xml.Linq;
using Excise.Formats.Shared;

namespace Excise.Formats.Xps;

/// <summary>The resources an element can use, and the part its references are relative to.</summary>
internal sealed class XpsScope(XpsScope? parent, string part)
{
    private readonly Dictionary<string, XElement> _resources = new(StringComparer.Ordinal);

    /// <summary>The part the markup stands in.</summary>
    public string Part { get; } = part;

    public void Add(string key, XElement resource) => _resources.TryAdd(key, resource);

    /// <summary>The resource called <paramref name="key"/>, from the nearest dictionary, and the scope it was written in.</summary>
    public (XElement Element, XpsScope Scope)? Find(string key)
    {
        for (var scope = this; scope != null; scope = scope.Parent)
        {
            if (scope._resources.TryGetValue(key, out var element))
                return (element, scope);
        }
        return null;
    }

    private XpsScope? Parent { get; } = parent;
}

/// <summary>A property's value: an attribute's text, or the element that says it at length. It is read in its own scope.</summary>
internal readonly record struct XpsValue(string? Text, XElement? Element, XpsScope Scope);

/// <summary>Reads XPS markup: children, properties and resources.</summary>
internal static class XpsMarkup
{
    private const string Compatibility = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    private static readonly HashSet<string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        "http://schemas.microsoft.com/xps/2005/06",
        "http://schemas.openxps.org/oxps/v1.0",
    };

    /// <summary>
    /// The XPS elements in <paramref name="parent"/>. Elements of other vocabularies are left out, and of
    /// an AlternateContent the first choice is taken that needs no other vocabulary.
    /// </summary>
    public static IEnumerable<XElement> Children(XElement parent)
    {
        foreach (var child in parent.Elements())
        {
            if (Known.Contains(child.Name.NamespaceName))
                yield return child;
            else if (child.Name.NamespaceName == Compatibility && child.Name.LocalName == "AlternateContent" && Chosen(child) is { } choice)
            {
                // A choice inside a choice is not followed.
                foreach (var inner in choice.Elements().Where(e => Known.Contains(e.Name.NamespaceName)))
                    yield return inner;
            }
        }
    }

    private static XElement? Chosen(XElement alternate) =>
        alternate.Elements().FirstOrDefault(e => e.Name.LocalName == "Choice"
            && ((string?)e.Attribute("Requires") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } needs
            && needs.All(prefix => e.GetNamespaceOfPrefix(prefix) is { } ns && Known.Contains(ns.NamespaceName)))
        ?? alternate.Elements().FirstOrDefault(e => e.Name.LocalName == "Fallback");

    /// <summary>
    /// The property <paramref name="name"/> of <paramref name="element"/>, written as an attribute or as
    /// a child such as Path.Fill, with a {StaticResource} followed. Null when it is not set.
    /// </summary>
    public static XpsValue? Property(XElement element, string name, XpsScope scope)
    {
        if ((string?)element.Attribute(name) is { } text)
        {
            if (ResourceKey(text) is not { } key)
                return new XpsValue(text, null, scope);
            return scope.Find(key) is { } found ? new XpsValue(null, found.Element, found.Scope) : null;
        }
        var child = Children(element).FirstOrDefault(e => e.Name.LocalName == $"{element.Name.LocalName}.{name}");
        return child != null && Children(child).FirstOrDefault() is { } value ? new XpsValue(null, value, scope) : null;
    }

    private static string? ResourceKey(string text)
    {
        var trimmed = text.AsSpan().Trim();
        const string Prefix = "{StaticResource";
        return trimmed.StartsWith(Prefix, StringComparison.Ordinal) && trimmed.EndsWith("}")
            ? trimmed[Prefix.Length..^1].Trim().ToString()
            : null;
    }

    /// <summary>The scope inside <paramref name="element"/>: a new one when it has a resource dictionary.</summary>
    public static XpsScope Enter(XElement element, XpsScope scope, ZipPackage package)
    {
        var holder = Children(element).FirstOrDefault(e => e.Name.LocalName == element.Name.LocalName + ".Resources");
        if (holder == null || Children(holder).FirstOrDefault(e => e.Name.LocalName == "ResourceDictionary") is not { } dictionary)
            return scope;

        var part = scope.Part;
        if ((string?)dictionary.Attribute("Source") is { } source)
        {
            if (ZipPackage.Resolve(scope.Part, source) is not { } remote || !package.Has(remote))
                return scope;
            // References inside a remote dictionary are relative to it.
            (dictionary, part) = (package.ReadXml(remote), remote);
        }
        var inner = new XpsScope(scope, part);
        foreach (var resource in Children(dictionary))
        {
            if (resource.Attributes().FirstOrDefault(a => a.Name.LocalName == "Key" && a.Name.NamespaceName.Length > 0)?.Value is { } key)
                inner.Add(key, resource);
        }
        // The elements that use a remote dictionary keep the page's part for their own references.
        return part == scope.Part ? inner : new XpsScope(inner, scope.Part);
    }
}
