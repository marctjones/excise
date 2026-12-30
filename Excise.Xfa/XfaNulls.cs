using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>How a null data value is written in the XML data document (XFA 3.3 p139-151, p999).</summary>
internal enum XfaNullType
{
    /// <summary>An empty element; an element marked <c>xsi:nil="true"</c> also loads as null. The default.</summary>
    Empty,

    /// <summary>No element at all; on input only an element marked <c>xsi:nil="true"</c> is null.</summary>
    Exclude,

    /// <summary>An empty element marked <c>xsi:nil="true"</c>; on input only such an element is null.</summary>
    Xsi,
}

/// <summary>
/// #2032: null data values. A data value is null when its element carries <c>xsi:nil="true"</c> (any
/// prefix, the 2001 namespace real forms use or the 2000/10 one the spec names, p139), whatever its
/// content (p139: "In XFA the element may be non-empty even when the value of xsi:nil is true"). How
/// a null is written back is the element's <c>nullType</c>, which only a data description sets
/// (<c>dd:nullType</c>, p999): the description named after the root subform, whose record the data root
/// is, is the default one (p987; the spec's examples spell the name <c>name</c> and <c>dd:name</c>),
/// a <c>dd:nullType</c> is inherited by the elements below it, and the highest-level data group defaults
/// to <c>empty</c> (p149).
/// </summary>
internal static class XfaNulls
{
    private const string DataDescriptionNamespace = "http://ns.adobe.com/data-description/";
    private const string DatasetsNamespace = "http://www.xfa.org/schema/xfa-data/1.0/";
    internal static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";

    /// <summary>The element carries <c>xsi:nil="true"</c> (p139): its value is null.</summary>
    public static bool IsNil(XElement element)
        => element.Attributes().Any(a => a.Name.LocalName == "nil"
                                         && a.Name.NamespaceName.EndsWith("XMLSchema-instance", StringComparison.Ordinal)
                                         && a.Value.Trim() is "true" or "1");

    /// <summary>
    /// The <c>nullType</c> of <paramref name="dataNode"/>: the nearest <c>dd:nullType</c> on the path of
    /// the default data description that mirrors the node's path from the record, else <c>empty</c>.
    /// <c>dd:group</c> wrappers in the description stand for no element and are looked through.
    /// </summary>
    public static XfaNullType Of(XElement dataNode)
    {
        var path = new List<XElement>();
        XElement? record = null;
        for (var e = dataNode; e != null; e = e.Parent)
        {
            if (e.Parent is { } parent && parent.Name.LocalName == "data" && parent.Name.NamespaceName == DatasetsNamespace)
            {
                record = e;
                break;
            }
            path.Add(e);
        }
        if (record == null || record.Parent?.Parent is not { } datasets)
            return XfaNullType.Empty;
        path.Reverse();

        var description = datasets.Elements()
            .FirstOrDefault(d => d.Name.LocalName == "dataDescription" && d.Name.NamespaceName == DataDescriptionNamespace
                                 && (d.Attribute("name") ?? d.Attribute(XName.Get("name", DataDescriptionNamespace)))?.Value == record.Name.LocalName);
        var current = description == null ? null : Child(description, record.Name);
        if (current == null)
            return XfaNullType.Empty;

        var nullType = Read(current) ?? XfaNullType.Empty;
        foreach (var step in path)
        {
            current = Child(current, step.Name);
            if (current == null)
                break;
            nullType = Read(current) ?? nullType;
        }
        return nullType;
    }

    private static XfaNullType? Read(XElement description)
        => description.Attribute(XName.Get("nullType", DataDescriptionNamespace))?.Value.Trim() switch
        {
            "empty" => XfaNullType.Empty,
            "exclude" => XfaNullType.Exclude,
            "xsi" => XfaNullType.Xsi,
            _ => null,
        };

    /// <summary>The description element for a data element named <paramref name="name"/>, looking through <c>dd:group</c>.</summary>
    private static XElement? Child(XElement description, XName name)
    {
        foreach (var child in description.Elements())
        {
            if (child.Name.NamespaceName == DataDescriptionNamespace)
            {
                if (child.Name.LocalName == "group" && Child(child, name) is { } inner)
                    return inner;
                continue;
            }
            if (child.Name == name)
                return child;
        }
        return null;
    }
}
