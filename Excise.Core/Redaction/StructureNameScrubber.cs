using System.Text.RegularExpressions;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// The internal names of the document structure (ISO 32000-2 §14.7): tag names, element IDs, attribute classes and
/// namespaces. One that holds a term gets a new name, and the same one everywhere the file uses it, so a tag still
/// leads to its standard type and a table cell to its heading. Names go whole even under
/// <see cref="CarrierScrubMode.Strip"/>, as in <see cref="FormNameScrubber"/>.
/// </summary>
internal static partial class StructureNameScrubber
{
    /// <summary>Attributes that hold a sentence, which loses only the term (Tables 384 and 387).</summary>
    private static readonly string[] Sentences = ["Summary", "Desc"];
    private static readonly string[] FileNames = ["F", "UF", "Desc"];
    private static readonly string[] PropertyTexts = ["V", "F"];

    /// <summary>The types of PDF 2.0 that <see cref="PdfStructTreeParser.StandardStructureTypes"/> leaves out, and the tags of §14.6 to §14.8 and §12.7.</summary>
    private static readonly HashSet<string> MoreStandardNames =
    [
        "DocumentFragment", "Aside", "Title", "FENote", "Sub", "Em", "Strong", "Artifact", "StructTreeRoot",
        "OC", "Tx", "ReversedChars", "Clip",
    ];

    /// <summary>Namespaces the standards name; they say which tags a file uses, not what it is about.</summary>
    private static readonly HashSet<string> StandardNamespaces =
        ["http://iso.org/pdf/ssn", "http://iso.org/pdf2/ssn", "http://www.w3.org/1998/Math/MathML"];

    [GeneratedRegex("^H[1-9][0-9]*$")]
    private static partial Regex HeadingLevel();

    private static bool IsStandard(string name) =>
        PdfStructTreeParser.StandardStructureTypes.Contains(name) || MoreStandardNames.Contains(name) || HeadingLevel().IsMatch(name);

    /// <param name="nodes">The structure tree root and every element.</param>
    internal static bool Scrub(PdfDocument document, IReadOnlyCollection<PdfDictionary> nodes, CarrierScrub scrub)
    {
        var root = document.Catalog?.ResolveDictionary(document, "StructTreeRoot");
        var classes = root?.ResolveDictionary(document, "ClassMap");

        var changed = RenameIds(document, root, nodes, classes, scrub);
        changed |= RenameClasses(document, nodes, classes, scrub);
        changed |= RenameTags(document, root, nodes, scrub);
        changed |= ScrubNamespaces(document, root, scrub);
        foreach (var attributes in AttributeDictionaries(document, nodes, classes))
            changed |= ScrubAttributes(document, attributes, scrub);
        foreach (var node in nodes)
            changed |= RemoveIfHit(document, node, "Phoneme", scrub, "a pronunciation");
        return changed;
    }

    // ── Element IDs: /ID, the ID tree, a cell's /Headers and structure destinations ──

    private static bool RenameIds(
        PdfDocument document, PdfDictionary? root, IReadOnlyCollection<PdfDictionary> nodes, PdfDictionary? classes, CarrierScrub scrub)
    {
        var tree = root?.ResolveDictionary(document, "IDTree");
        var ids = nodes.Select(n => Text(document, n, "ID"))
            .Concat(NameTreeKeyCarrierScrubber.KeyTexts(document, tree));
        var names = new NewNames(scrub, ids);
        var changed = false;
        foreach (var node in nodes)
            if (names.For(Text(document, node, "ID")) is { } id)
            {
                node.SetString("ID", id);
                changed = true;
            }

        if (tree != null) changed |= RenameTree(document, tree, names, scrub);

        foreach (var attributes in AttributeDictionaries(document, nodes, classes))
            if (attributes.ResolveArray(document, "Headers") is { } headers)
                for (var i = 0; i < headers.Count; i++)
                    if (document.Resolve(headers[i]) is PdfString header && names.For(header.Value) is { } id)
                    {
                        headers[i] = new PdfString(id);
                        changed = true;
                    }

        // A structure destination may name its element by ID (§12.3.2.3).
        foreach (var dictionary in RedactionFeatureStripper.ReachableDictionaries(document))
            if (dictionary.ResolveArray(document, "SD") is { Count: > 0 } place
                && document.Resolve(place[0]) is PdfString target && names.For(target.Value) is { } id)
            {
                place[0] = new PdfString(id);
                changed = true;
            }
        Record(scrub, names, "an element's ID");
        return changed;
    }

    private static bool RenameTree(PdfDocument document, PdfDictionary tree, NewNames names, CarrierScrub scrub)
    {
        var pairs = new List<(PdfObject Key, PdfObject Value)>();
        var renamed = false;
        foreach (var (key, value) in PdfNameTree.Enumerate(document, tree))
        {
            var id = document.Resolve(key) is PdfString text ? names.For(text.Value) : null;
            pairs.Add((id is null ? key : new PdfString(id), value));
            renamed |= id != null;
        }
        // A /Limits bound repeats a key; a stale one can hold a key that is gone.
        renamed |= PdfNameTree.Nodes(document, tree).Any(node =>
            node.ResolveArray(document, "Limits") is { } limits
            && limits.Any(bound => document.Resolve(bound) is PdfString b && scrub.MustGoWhole(b.Value)));
        if (renamed) PdfNameTree.Rewrite(document, tree, pairs);
        return renamed;
    }

    // ── Attribute classes: /C and the class map ──

    private static bool RenameClasses(
        PdfDocument document, IReadOnlyCollection<PdfDictionary> nodes, PdfDictionary? classes, CarrierScrub scrub)
    {
        var names = new NewNames(scrub, (classes?.Keys ?? []).Select(k => k.Value)
            .Concat(nodes.SelectMany(n => NamesIn(document, n, "C"))));
        var changed = classes != null && RenameKeys(classes, names);
        foreach (var node in nodes) changed |= RenameValue(document, node, "C", names);
        Record(scrub, names, "an attribute class");
        return changed;
    }

    // ── Tag names: /S, the role maps and the marks in the page content ──

    private static bool RenameTags(
        PdfDocument document, PdfDictionary? root, IReadOnlyCollection<PdfDictionary> nodes, CarrierScrub scrub)
    {
        var maps = Namespaces(document, root).Select(ns => ns.ResolveDictionary(document, "RoleMapNS"))
            .Append(root?.ResolveDictionary(document, "RoleMap"))
            .OfType<PdfDictionary>().Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance).ToList();
        var names = new NewNames(scrub,
            nodes.SelectMany(n => NamesIn(document, n, "S"))
                .Concat(maps.SelectMany(m => m.Keys.SelectMany(k => NamesIn(document, m, k.Value).Append(k.Value)))),
            IsStandard);

        var changed = false;
        foreach (var node in nodes) changed |= RenameValue(document, node, "S", names);
        foreach (var map in maps)
        {
            changed |= RenameKeys(map, names);
            foreach (var key in map.Keys.ToList()) changed |= RenameValue(document, map, key.Value, names);
        }
        changed |= RenameMarks(document, names, scrub);
        Record(scrub, names, "a tag");
        return changed;
    }

    /// <summary>The tag of <c>BMC</c>, <c>BDC</c>, <c>MP</c> and <c>DP</c>, often the element's own (§14.6).</summary>
    private static bool RenameMarks(PdfDocument document, NewNames names, CarrierScrub scrub)
    {
        var changed = MarkedContentCarrierScrubber.RewriteEveryContentStream(document,
            bytes => HoldsNameWithTerm(bytes, scrub),
            content =>
            {
                List<ContentOperator>? edited = null;
                for (var i = 0; i < content.Operators.Count; i++)
                {
                    var op = content.Operators[i];
                    if (op.Name is not ("BMC" or "BDC" or "MP" or "DP") || op.Operands.Count == 0
                        || op.Operands[0] is not PdfName tag || names.For(tag.Value) is not { } name) continue;
                    edited ??= [.. content.Operators];
                    edited[i] = new ContentOperator(op.Name, [new PdfName(name), .. op.Operands.Skip(1)]);
                }
                return edited is null ? null : new ContentStream(edited)
                {
                    SourceBytes = content.SourceBytes,
                    SourceArrayBoundaries = content.SourceArrayBoundaries,
                };
            }, out _);   // MarkedContent and UnexecutedOperands report the streams that can't be read
        return changed;
    }

    /// <summary>Does the stream write a name that holds a term? Read from its bytes, so that few streams are parsed.</summary>
    private static bool HoldsNameWithTerm(byte[] bytes, CarrierScrub scrub)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = Array.IndexOf(bytes, (byte)'/'); i >= 0; i = Array.IndexOf(bytes, (byte)'/', i + 1))
        {
            var end = i + 1;
            while (end < bytes.Length && bytes[end] > 0x20 && "()<>[]{}/%".IndexOf((char)bytes[end], StringComparison.Ordinal) < 0) end++;
            var written = System.Text.Encoding.Latin1.GetString(bytes, i + 1, end - i - 1);
            if (seen.Add(written) && (written.Contains('#') || scrub.Matches(written))) return true;
        }
        return false;
    }

    // ── Namespaces and attributes ──

    private static bool ScrubNamespaces(PdfDocument document, PdfDictionary? root, CarrierScrub scrub)
    {
        var spaces = Namespaces(document, root).ToList();
        var names = new NewNames(scrub, spaces.Select(ns => Text(document, ns, "NS")), StandardNamespaces.Contains);
        var changed = false;
        foreach (var space in spaces)
        {
            if (names.For(Text(document, space, "NS")) is { } name)
            {
                space.SetString("NS", name);
                changed = true;
            }
            // The file that describes the namespace: its name is all this document has of it.
            var schema = document.Resolve(space.GetOptional("Schema") ?? PdfNull.Instance);
            var files = schema is PdfDictionary spec
                ? FileNames.Select(key => Text(document, spec, key))
                : [(schema as PdfString)?.Value];
            if (files.Any(scrub.MustGoWhole))
            {
                space.Remove("Schema");
                scrub.RecordWhole("a namespace's schema");
                changed = true;
            }
        }
        Record(scrub, names, "a namespace");
        return changed;
    }

    private static bool ScrubAttributes(PdfDocument document, PdfDictionary attributes, CarrierScrub scrub)
    {
        var changed = false;
        foreach (var key in attributes.Keys.Select(k => k.Value).ToList())
        {
            if (!Sentences.Contains(key)) changed |= RemoveIfHit(document, attributes, key, scrub, "an attribute");
            else if (scrub.TryApply(Text(document, attributes, key), out var left))
            {
                attributes.SetString(key, left);
                changed = true;
            }
        }

        // User properties (Table 362): /N is a name, /V and /F are what it says.
        if (document.Resolve(attributes.GetOptional("O") ?? PdfNull.Instance) is not PdfName { Value: "UserProperties" }
            || attributes.ResolveArray(document, "P") is not { } properties) return changed;
        var kept = new List<PdfObject>();
        foreach (var item in properties)
        {
            if (document.Resolve(item) is PdfDictionary property)
            {
                if (scrub.MustGoWhole(Text(document, property, "N")))
                {
                    scrub.RecordWhole("a user property");
                    continue;
                }
                foreach (var key in PropertyTexts)
                {
                    if (!scrub.TryApply(Text(document, property, key), out var left)) continue;
                    property.SetString(key, left);
                    changed = true;
                }
            }
            kept.Add(item);
        }
        if (kept.Count == properties.Count) return changed;
        attributes.Set("P", new PdfArray(kept));
        return true;
    }

    // ── Helpers ──

    private static void Record(CarrierScrub scrub, NewNames names, string what)
    {
        foreach (var name in names.Given) scrub.RecordWhole($"{what}, now \"{name}\"");
    }

    private static string? Text(PdfDocument document, PdfDictionary dictionary, string key) =>
        CarrierStringReader.ResolveStringOrNull(document, dictionary, key);

    private static bool RemoveIfHit(PdfDocument document, PdfDictionary dictionary, string key, CarrierScrub scrub, string what)
    {
        if (!scrub.MustGoWhole(Text(document, dictionary, key))) return false;
        dictionary.Remove(key);
        scrub.RecordWhole(what);
        return true;
    }

    private static IEnumerable<PdfDictionary> Namespaces(PdfDocument document, PdfDictionary? root) =>
        (root?.ResolveArray(document, "Namespaces") ?? []).Select(document.Resolve).OfType<PdfDictionary>();

    /// <summary>Every attribute dictionary: in <c>/A</c> of an element and in the class map, alone or in an array.</summary>
    private static List<PdfDictionary> AttributeDictionaries(
        PdfDocument document, IReadOnlyCollection<PdfDictionary> nodes, PdfDictionary? classes) =>
        nodes.Select(n => n.GetOptional("A")).Concat((classes ?? []).Select(entry => (PdfObject?)entry.Value))
            .OfType<PdfObject>().Select(document.Resolve)
            .SelectMany(value => value is PdfArray several ? several.Select(document.Resolve) : [value])
            .OfType<PdfDictionary>().Distinct<PdfDictionary>(ReferenceEqualityComparer.Instance).ToList();

    /// <summary>The names an entry holds: one, or several in an array, as with <c>/C</c> or a namespace's role.</summary>
    private static IEnumerable<string> NamesIn(PdfDocument document, PdfDictionary dictionary, string key) =>
        document.Resolve(dictionary.GetOptional(key) ?? PdfNull.Instance) switch
        {
            PdfName one => [one.Value],
            PdfArray several => several.Select(document.Resolve).OfType<PdfName>().Select(name => name.Value),
            _ => [],
        };

    private static bool RenameValue(PdfDocument document, PdfDictionary dictionary, string key, NewNames names)
    {
        var changed = false;
        switch (document.Resolve(dictionary.GetOptional(key) ?? PdfNull.Instance))
        {
            case PdfName one when names.For(one.Value) is { } name:
                dictionary.Set(key, new PdfName(name));
                return true;
            case PdfArray several:
                for (var i = 0; i < several.Count; i++)
                {
                    if (document.Resolve(several[i]) is not PdfName item || names.For(item.Value) is not { } renamed) continue;
                    several[i] = new PdfName(renamed);
                    changed = true;
                }
                break;
        }
        return changed;
    }

    private static bool RenameKeys(PdfDictionary dictionary, NewNames names)
    {
        var changed = false;
        foreach (var key in dictionary.Keys.Select(k => k.Value).ToList())
        {
            if (names.For(key) is not { } name) continue;
            var value = dictionary.GetOptional(key)!;
            dictionary.Remove(key);
            dictionary.Set(name, value);
            changed = true;
        }
        return changed;
    }
}
