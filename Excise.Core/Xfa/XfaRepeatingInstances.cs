using System.Xml.Linq;
using Excise.Core.Document;

namespace Excise.Core.Xfa;

/// <summary>
/// Adds or removes instances of a repeating subform of a laid-out dynamic form
/// (#2032), by writing the datasets the next merge reads.
/// </summary>
internal static class XfaRepeatingInstances
{
    /// <summary>
    /// #2032: add one instance of a repeating subform of a laid-out DYNAMIC form for each of
    /// <paramref name="expressions"/> (after its last one), or remove each instance they name, as the
    /// instance manager's <c>addInstance</c> and <c>removeInstance</c> do (XFA 3.3 p786: never above
    /// <c>occur max</c> or below <c>min</c>). Every expression is resolved against the form as it is before
    /// the change, so two removals name the instances the form had, and all are checked before anything
    /// changes. The change is made in the datasets, which a merge reads the instances from: every
    /// instance is given an explicit data group (<c>xfa:dataNode="dataGroup"</c>, p149, so an empty one
    /// stays a group), and one is added after the last or the named one removed. The caller lays the form
    /// out again. Only a named subform that binds by name (<c>match="once"</c>) is managed: a nameless or
    /// <c>match="none"</c> one has no data to count its instances by, and a <c>global</c> or
    /// <c>dataRef</c> one does not own the data it binds. As for a fill, a form with an XML signature
    /// (p559) and a subform that is not open to the user (its own or an enclosing <c>access</c>, p727)
    /// are refused. Returns null when stored, else why not, with nothing stored.
    /// </summary>
    internal static string? Write(PdfDocument document, IReadOnlyList<string> expressions, bool add, Action<string> note)
    {
        if (!XfaXmlCarrier.TryGetXfa(document, out _, out var entry))
            return "the document has no XFA form.";
        if (XfaPackets.TryRead(document, out var packets, out _) && packets!.HasXmlSignature)
            return "the form carries an XML signature, whose signed data must not change (XFA 3.3 p559).";
        var snapshot = XfaDatasetSnapshot.TryBuild(document, document.Resolve(entry), out var reason);
        if (snapshot == null)
            return reason;

        // Resolve and check every expression first: nothing changes unless all can be applied.
        var plans = new List<(string Expression, List<XfaFormNode> Chain, XfaFormNode? Target, List<XfaFormNode> Instances)>();
        foreach (var expression in expressions)
        {
            if (!XfaSyncPaths.ResolveInstances(snapshot.Form, expression, out var chain, out var target, out var instances))
                return $"'{expression}': no subform of the XFA form has that SOM name.";
            if (!add && target == null)
                return $"'{expression}': no instance of the subform has that SOM name.";

            if (UnmanagedReason(chain) is { } unmanaged)
                return $"'{expression}': {unmanaged}";
            if (!add && plans.Any(p => ReferenceEquals(p.Target, target)))
                return $"'{expression}': that instance is already removed by an earlier expression.";
            plans.Add((expression, chain, target, instances));
        }

        // One subform's instances are the same list for every expression that names them.
        foreach (var group in plans.GroupBy(p => p.Instances.Count == 0 ? (object)p.Chain[^1].Element : p.Instances[0]))
        {
            var first = group.First();
            int count = first.Instances.Count, changes = group.Count();
            var (min, max, _) = XfaMerge.Occur(first.Chain[^1].Element);
            if (add && max >= 0 && count + changes > max)
                return $"'{first.Expression}': it has {count} instance(s), and {count + changes} would be more than its occur max={max} allows.";
            if (!add && count - changes < min)
                return $"'{first.Expression}': it has {count} instance(s), and {count - changes} would be fewer than its occur min={min} allows.";
        }

        var refusals = new List<string>();
        var scopes = new List<XElement>();
        foreach (var plan in plans)
        {
            XElement? scope;
            try
            {
                scope = new XfaDatasetWriter(snapshot, plan.Chain, refusals.Add).EnsureScope(new XfaDatasetField(plan.Expression, Array.Empty<string>()));
            }
            catch (XfaLayoutException ex)
            {
                return ex.Message;
            }
            if (refusals.Count > 0)
                return refusals[0];
            if (scope == null)
                return "the form has no data record to hold its instances.";
            scopes.Add(scope);
        }

        for (int i = 0; i < plans.Count; i++)
        {
            var (_, chain, target, instances) = plans[i];
            var scope = scopes[i];
            var name = chain[^1].Element.Attr("name")!;
            var ns = XfaDatasetWriter.ChildNamespace(scope);
            XElement NewGroup() => new(ns + name, new XAttribute(XName.Get("dataNode", XfaDatasetRules.DefaultDataNamespace), "dataGroup"));
            void Append(XElement group)
            {
                var last = scope.Elements().LastOrDefault(e => e.Name.LocalName == name);
                if (last != null)
                    last.AddAfterSelf(group);
                else
                    scope.Add(group);
            }

            // Instances the merge made up to occur min have no data group yet; they get one so that the
            // count survives the change (the merge makes max(data groups, min) instances).
            foreach (var instance in instances.Where(n => n.DataScope == null))
            {
                instance.DataScope = NewGroup();
                Append(instance.DataScope);
            }
            if (add)
                Append(NewGroup());
            else
                target!.DataScope!.Remove();
        }

        snapshot.Store(document, note);
        return null;
    }

    /// <summary>
    /// Why the instances of the subform at the end of <paramref name="chain"/> cannot be added or removed
    /// (<see cref="Write"/>); null when they can.
    /// </summary>
    private static string? UnmanagedReason(List<XfaFormNode> chain)
    {
        var element = chain[^1].Element;
        var match = XfaDatasetRules.BindMatch(element);
        if (string.IsNullOrEmpty(element.Attr("name")) || match == "none")
            return "the subform binds no data, so its instances cannot be added or removed.";
        if (match is "global" or "dataRef" || element.Attr("scope") == "none")
            return $"the subform binds its data with match=\"{match}\"{(element.Attr("scope") == "none" ? " and scope=\"none\"" : "")}, which excise does not add or remove instances of.";
        if (chain.Select(n => XfaFieldMap.AccessOf(n.Element)).Max() is var access && access != XfaAccess.Open)
            return $"its access is {access switch { XfaAccess.ReadOnly => "readOnly", XfaAccess.Protected => "protected", _ => "nonInteractive" }} (on the subform or an enclosing one, p727).";
        return null;
    }

    /// <summary>
    /// #2032: what <see cref="Write"/> would find for the repeating subform
    /// <paramref name="expression"/> names in <paramref name="form"/>, without changing anything: its
    /// instance count, its <c>occur</c> limits, and why its instances cannot be added or removed at all
    /// (null when they can; the XML signature is the caller's check). False when the expression names no
    /// subform. The app enables its row controls from this, so it never offers what the write refuses.
    /// </summary>
    internal static bool Query(XfaFormNode form, string expression, out int count, out int min, out int max, out string? refusal)
    {
        count = min = max = 0;
        refusal = null;
        if (!XfaSyncPaths.ResolveInstances(form, expression, out var chain, out _, out var instances))
            return false;
        count = instances.Count;
        (min, max, _) = XfaMerge.Occur(chain[^1].Element);
        refusal = UnmanagedReason(chain);
        return true;
    }
}
