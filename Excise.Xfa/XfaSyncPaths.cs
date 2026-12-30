using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// Resolves a fill's SOM name against the merged form. Field names go through
/// <see cref="XfaFormSom"/>; a repeating subform's instances are named here,
/// including a subform that currently has none (XFA 3.3 p353).
/// </summary>
internal static class XfaSyncPaths
{
    internal static List<XfaFormNode>? ResolveStaticField(XfaFormNode form, string fullName, out bool ambiguous)
        => XfaFormSom.ResolveChainLenient(form, fullName, out ambiguous);

    internal static List<XfaFormNode>? ResolveDynamicField(XfaFormNode form, string somPath)
        => XfaFormSom.ResolveChain(form, somPath);

    /// <summary>
    /// The instances of the repeating subform <paramref name="expression"/> names, and the chain from the
    /// root to the instance it names (<paramref name="target"/>) or, when it names none, to a stand-in
    /// for the template subform. A subform with no instance (occur min 0, no data) has no node to name,
    /// so the last segment is also looked up among the template children of its parent, as its instance
    /// manager <c>_Name</c> is (XFA 3.3 p353), through subform sets, areas and nameless subforms (data
    /// transparent, p95).
    /// </summary>
    internal static bool ResolveInstances(XfaFormNode form, string expression, out List<XfaFormNode> chain,
        out XfaFormNode? target, out List<XfaFormNode> instances)
    {
        target = null;
        instances = new List<XfaFormNode>();
        var found = XfaFormSom.ResolveChain(form, expression);
        if (found is { Count: >= 2 } && found[^1].Kind == XfaNodeKind.Subform)
        {
            chain = found;
            var named = found[^1];
            target = named;
            instances = found[^2].Children.Where(c => ReferenceEquals(c.Element, named.Element)).ToList();
            return true;
        }

        chain = new List<XfaFormNode>();
        int dot = expression.LastIndexOf('.');
        if (dot <= 0)
            return false;
        var segment = expression[(dot + 1)..];
        int bracket = segment.IndexOf('[');
        if (bracket >= 0)
            segment = segment[..bracket];
        segment = segment.TrimStart('_');
        var parents = XfaFormSom.ResolveChain(form, expression[..dot]);
        if (segment.Length == 0 || parents == null || !parents[^1].IsContainer)
            return false;

        var parent = parents[^1];
        var element = TemplateSubform(parent.Element, segment);
        if (element == null)
            return false;
        Collect(parent, element, instances);
        chain = parents.Append(new XfaFormNode(XfaNodeKind.Subform, element)).ToList();
        return true;

        static XElement? TemplateSubform(XElement container, string name)
        {
            foreach (var child in container.Elements())
            {
                switch (child.Name.LocalName)
                {
                    case "subform" when child.Attr("name") == name:
                        return child;
                    case "subform" when string.IsNullOrEmpty(child.Attr("name")):
                    case "subformSet":
                    case "area":
                        if (TemplateSubform(child, name) is { } inner)
                            return inner;
                        break;
                }
            }
            return null;
        }

        static void Collect(XfaFormNode node, XElement element, List<XfaFormNode> into)
        {
            foreach (var child in node.Children)
            {
                if (ReferenceEquals(child.Element, element))
                    into.Add(child);
                else if (child.Kind == XfaNodeKind.Area || (child.Kind == XfaNodeKind.Subform && string.IsNullOrEmpty(child.Element.Attr("name"))))
                    Collect(child, element, into);
            }
        }
    }
}
