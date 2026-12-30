using System.Globalization;
using System.Xml.Linq;

namespace Excise.Core.Xfa;

/// <summary>
/// A small subset of XFA SOM expressions for <c>bind match="dataRef"</c> and
/// <c>bindItems</c>: <c>$</c> (current data scope), <c>$record</c> (the root
/// data group), <c>$data</c> (its parent), <c>!</c> or <c>xfa.datasets.</c>
/// (the datasets packet), dotted names, <c>..</c> for descendants, and
/// <c>[n]</c> / <c>[*]</c> indexes.
/// </summary>
/// <remarks>
/// Anything else (predicates, <c>$template</c>, script calls) resolves to
/// nothing, so the field shows its template value.
/// </remarks>
internal static class XfaSom
{
    private static readonly System.Buffers.SearchValues<char> SomOperators = System.Buffers.SearchValues.Create(".[$!#");

    /// <param name="datasets">
    /// The <c>&lt;xfa:datasets&gt;</c> element that <c>!</c> and <c>xfa.datasets</c> start from; when
    /// null, the grandparent of <paramref name="dataRoot"/>.
    /// </param>
    public static List<XElement> Evaluate(
        string? expression, XElement? scope, XElement? dataRoot, XfaBudget budget, XElement? datasets = null)
    {
        var empty = new List<XElement>();
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > 1024)
            return empty;

        var path = new SomPath(expression);
        XElement? start = path.Start switch
        {
            SomStart.Record => dataRoot,
            SomStart.Data => dataRoot?.Parent,
            SomStart.Scope or SomStart.Name => scope,
            SomStart.Datasets => datasets ?? dataRoot?.Parent?.Parent,
            _ => null,
        };
        if (start == null)
            return empty;

        var current = new List<XElement> { start };
        while (path.More)
        {
            budget.Tick();
            if (path.Next(out var step) != null)
                return empty;
            var (descendant, name, index) = (step.Descendant, step.Name.TrimStart('#'), step.Index);
            if (name.Length == 0)
                return empty;

            var next = new List<XElement>();
            // #2653: the subtrees of nested nodes overlap, so ".." can meet one node many times over.
            // Each is kept once, where it was first met; "." cannot meet one twice.
            var seen = descendant && current.Count > 1 ? new HashSet<XElement>() : null;
            foreach (var node in current)
            {
                var candidates = descendant ? node.Descendants() : node.Elements();
                var matches = new List<XElement>();
                foreach (var candidate in candidates)
                {
                    budget.Tick();
                    if (name == "*" || candidate.Name.LocalName == name)
                        matches.Add(candidate);
                }

                if (index == "*")
                {
                    next.AddRange(seen == null ? matches : matches.Where(seen.Add));
                }
                else if (int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)
                         && i >= 0 && i < matches.Count)
                {
                    if (seen == null || seen.Add(matches[i]))
                        next.Add(matches[i]);
                }
                else if (!int.TryParse(index, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                {
                    // A predicate or relative index: not supported.
                    return empty;
                }
            }

            current = next;
            if (current.Count == 0)
                return current;
        }

        return current;
    }

    /// <summary>
    /// The data node a <c>bind match="dataRef"</c> expression names, created when it does not exist
    /// (XFA 3.3 p199, #2021): "the binding process creates one with default properties", and any
    /// missing ancestor "so that the referenced data node can link into the Data DOM". A step with
    /// <c>..</c> refuses ("such an expression is ambiguous"); <c>[*]</c> adds one more instance, or
    /// index 0 when nothing matches. Excise also refuses what it cannot create without inventing
    /// other data: an index past the next free one, a predicate, a <c>*</c> name, or a start other
    /// than <c>$record</c>, <c>$data</c>, <c>$</c> or a bare relative name.
    /// </summary>
    /// <param name="scope">The data scope <c>$</c> and a bare relative name start from.</param>
    /// <param name="newChild">Creates (and appends) a child data node of the given name under a parent.</param>
    /// <param name="another">Create one more node even when the expression names some already, for a row to add.</param>
    /// <param name="created">True when at least one node was created.</param>
    /// <param name="refusal">Why nothing was created, when the result is null.</param>
    public static XElement? EvaluateOrCreate(
        string? expression, XElement? scope, XElement dataRoot, XfaBudget budget,
        Func<XElement, string, XElement> newChild, out bool created, out string? refusal, bool another = false)
    {
        created = false;
        refusal = null;
        if (!another && Evaluate(expression, scope, dataRoot, budget).FirstOrDefault() is { } existing)
            return existing;

        var path = new SomPath(expression ?? string.Empty);
        XElement? current;
        switch (path.Start)
        {
            case SomStart.Record: current = dataRoot; break;
            case SomStart.Data: current = dataRoot.Parent; break;
            case SomStart.Scope: current = scope; break;
            case SomStart.Name when path.BeginsAsAName: current = scope; break;
            default:
                refusal = $"its dataRef '{expression}' does not start at $record, $data or $";
                return null;
        }
        if (current == null)
        {
            refusal = $"its dataRef '{expression}' starts at a data node that does not exist";
            return null;
        }
        if (!path.More)
        {
            refusal = $"its dataRef '{expression}' names a scope, not a data node";
            return null;
        }

        // Validate the whole path before creating anything, so a refusal leaves the data as it was.
        var steps = new List<(string Name, string Index)>();
        while (path.More)
        {
            budget.Tick();
            var problem = path.Next(out var step);
            if (step.Descendant)
                problem = "contains '..', which is ambiguous, so no node is created (XFA 3.3 p199)";
            if (problem != null)
            {
                refusal = $"its dataRef '{expression}' {problem}";
                return null;
            }
            var (_, name, index) = step;
            if (name.Length == 0 || name == "*" || !IsXmlName(name))
            {
                refusal = $"its dataRef '{expression}' has a step '{name}' that is not a data node name";
                return null;
            }
            if (index != "*" && !(int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            {
                refusal = $"its dataRef '{expression}' has an index '[{index}]' excise does not create";
                return null;
            }
            steps.Add((name, index));
        }

        // Plan, then create: the first step whose node is missing and every step after it.
        var plan = new List<(XElement? Node, string Name, int Before)>();
        XElement? walk = current;
        foreach (var (name, index) in steps)
        {
            budget.Tick();
            if (walk == null)
            {
                if (!Missing(index == "*" ? 0 : int.Parse(index, NumberStyles.None, CultureInfo.InvariantCulture), out refusal))
                    return null;
                continue;
            }
            var matches = walk.Elements().Where(e => e.Name.LocalName == name).ToList();
            if (index == "*")
            {
                plan.Add((null, name, 0));     // p199: one more instance of the object matching "*"
                walk = null;
                continue;
            }
            int i = int.Parse(index, NumberStyles.None, CultureInfo.InvariantCulture);
            if (i < matches.Count)
            {
                plan.Add((matches[i], name, 0));
                walk = matches[i];
            }
            else
            {
                if (!Missing(i - matches.Count, out refusal))
                    return null;
                walk = null;
            }

            // #2631: name[i] needs the ones before it to be the i-th at all, so those are created empty.
            // The index is the file's to choose, hence the limit.
            bool Missing(int before, out string? refused)
            {
                refused = before > MaxNodesBefore
                    ? $"its dataRef '{expression}' indexes [{index}], {before} past the last {name}, more than excise creates"
                    : null;
                plan.Add((null, name, before));
                return refused == null;
            }
        }

        var node = current;
        foreach (var (existingNode, name, before) in plan)
        {
            if (existingNode != null)
            {
                node = existingNode;
                continue;
            }
            for (int k = 0; k < before; k++)
                newChild(node, name);
            node = newChild(node, name);
            created = true;
        }
        return node;
    }

    /// <summary>
    /// The path names all nodes of one name under one parent (<c>$.order.item[*]</c>), so that another one belongs
    /// behind the last (#2920).
    /// </summary>
    public static bool NamesAllOfOne(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > 1024)
            return false;
        var path = new SomPath(expression);
        while (path.More)
        {
            if (path.Next(out var step) != null || step.Descendant || (step.Index == "*") == path.More)
                return false;
        }
        return path.Start is SomStart.Record or SomStart.Data or SomStart.Scope || (path.Start == SomStart.Name && path.BeginsAsAName);
    }

    /// <summary>Where a path starts.</summary>
    private enum SomStart
    {
        /// <summary>A <c>$</c> object excise doesn't know.</summary>
        Unknown,
        Record,
        Data,
        /// <summary><c>$</c>, the current data scope.</summary>
        Scope,
        /// <summary>The datasets packet: <c>!</c> or <c>xfa.datasets.</c></summary>
        Datasets,
        /// <summary>A bare name, under the current data scope.</summary>
        Name,
    }

    /// <param name="Descendant">The step came after <c>..</c>, not <c>.</c></param>
    /// <param name="Name">As written, so it can be empty.</param>
    /// <param name="Index">What the brackets hold, or "0" without any.</param>
    private readonly record struct SomStep(bool Descendant, string Name, string Index);

    /// <summary>The one reader of the path syntax (#2888): a start, then steps. What a step means is the caller's.</summary>
    private struct SomPath
    {
        private readonly string _rest;
        private int _pos;

        public SomPath(string expression)
        {
            var expr = expression.Trim();
            // "!" is the short form of "xfa.datasets." (XFA 3.3 p125); IRCC's bindItems use the long one.
            const string datasetsPrefix = "xfa.datasets.";
            (Start, _rest) = expr switch
            {
                _ when expr.StartsWith("$record", StringComparison.Ordinal) => (SomStart.Record, expr["$record".Length..]),
                _ when expr.StartsWith("$data", StringComparison.Ordinal) => (SomStart.Data, expr["$data".Length..]),
                "$" or ['$', '.', ..] => (SomStart.Scope, expr[1..]),
                ['$', ..] => (SomStart.Unknown, ""),
                ['!', ..] => (SomStart.Datasets, "." + expr[1..]),
                _ when expr.StartsWith(datasetsPrefix, StringComparison.Ordinal) => (SomStart.Datasets, "." + expr[datasetsPrefix.Length..]),
                _ => (SomStart.Name, "." + expr),
            };
        }

        public SomStart Start { get; }

        /// <summary>The first character can start a name.</summary>
        public readonly bool BeginsAsAName => _rest.Length > 1 && (char.IsLetter(_rest[1]) || _rest[1] == '_');

        public readonly bool More => _pos < _rest.Length;

        /// <summary>Read a step; what is wrong with it when it can't be read, else null.</summary>
        public string? Next(out SomStep step)
        {
            step = default;
            if (_rest[_pos] != '.')
                return "is not a dotted path excise can create";
            var descendant = string.CompareOrdinal(_rest, _pos, "..", 0, 2) == 0;
            _pos += descendant ? 2 : 1;

            int nameStart = _pos;
            while (More && _rest[_pos] != '.' && _rest[_pos] != '[')
                _pos++;
            var name = _rest[nameStart.._pos];
            step = new SomStep(descendant, name, "0");
            if (!More || _rest[_pos] != '[')
                return null;

            int close = _rest.IndexOf(']', _pos);
            if (close < 0)
                return "has an unclosed index";
            step = step with { Index = _rest[(_pos + 1)..close].Trim() };
            _pos = close + 1;
            return null;
        }
    }

    /// <summary>Empty same-named nodes created before the one an index names (#2631).</summary>
    private const int MaxNodesBefore = 200;

    private static bool IsXmlName(string name)
    {
        try
        {
            System.Xml.XmlConvert.VerifyNCName(name);
            return true;
        }
        catch (System.Xml.XmlException)
        {
            return false;
        }
    }

    /// <summary>
    /// The text of the data value <paramref name="relative"/> names inside <paramref name="node"/>, for
    /// <c>bindItems labelRef</c> and <c>valueRef</c> (XFA 3.3 p212, p624). <c>$</c> is the node itself.
    /// A plain name may be an XML attribute: the data loader loads attributes as data values by default
    /// and places them before the element's content (p142), so an attribute wins over a same-named
    /// child element. Null when nothing matches.
    /// </summary>
    public static string? ItemText(XElement node, string? relative, XfaBudget budget)
    {
        if (string.IsNullOrWhiteSpace(relative))
            return null;
        var expr = relative.Trim();
        if (expr == "$")
            return node.Value;
        if (expr.StartsWith("$.", StringComparison.Ordinal))
            expr = expr[2..];

        bool plainName = expr.Length > 0 && expr.AsSpan().IndexOfAny(SomOperators) < 0;
        if (plainName)
        {
            if (node.Attributes().FirstOrDefault(a => a.Name.NamespaceName.Length == 0 && a.Name.LocalName == expr) is { } attribute)
                return attribute.Value;
            return node.Elements().FirstOrDefault(e => e.Name.LocalName == expr)?.Value;
        }

        return Evaluate(expr, node, dataRoot: null, budget).FirstOrDefault()?.Value;
    }
}
