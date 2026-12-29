using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

/// <summary>
/// Gives a form field whose name holds a term a new name, and the same one everywhere the file refers to it.
/// The states of a check box or radio button (its export values) are names too. A name goes whole even under
/// <see cref="CarrierScrubMode.Strip"/>: <c>applicant_na_</c> still says which word was cut.
/// </summary>
internal static class FormNameScrubber
{
    private static readonly string[] Appearances = ["N", "D", "R"];
    private static readonly string[] ChosenStates = ["AS", "V", "DV"];

    internal static bool Scrub(PdfDocument document, IReadOnlyList<PdfDictionary> fields, CarrierScrub scrub)
    {
        var names = new Names(scrub, fields.Select(f => CarrierStringReader.ResolveStringOrNull(document, f, "T")));
        var changed = false;
        foreach (var field in fields)
        {
            if (names.For(CarrierStringReader.ResolveStringOrNull(document, field, "T")) is { } name)
            {
                field.SetString("T", name);
                scrub.RecordWhole($"now \"{name}\"");
                changed = true;
            }
            // The name the field is exported under; without it the field's own name is used.
            if (scrub.MustGoWhole(CarrierStringReader.ResolveStringOrNull(document, field, "TM")))
            {
                field.Remove("TM");
                scrub.RecordWhole("an export name");
                changed = true;
            }
        }

        changed |= RenameReferences(document, names);
        return RenameStates(document, fields, scrub) | changed;
    }

    /// <summary>
    /// Actions and signature locks name fields by their full name: <c>/Fields</c> of a reset or a lock, and the
    /// <c>/T</c> of an action that hides fields.
    /// </summary>
    private static bool RenameReferences(PdfDocument document, Names names)
    {
        var changed = false;
        foreach (var dictionary in RedactionFeatureStripper.ReachableDictionaries(document))
        {
            var key = dictionary.GetNameOrNull("S") == "Hide" ? "T" : "Fields";
            switch (document.Resolve(dictionary.GetOptional(key) ?? PdfNull.Instance))
            {
                case PdfString one when names.ForFullName(one.Value) is { } name:
                    dictionary.SetString(key, name);
                    changed = true;
                    break;
                case PdfArray several:
                    for (var i = 0; i < several.Count; i++)
                    {
                        if (document.Resolve(several[i]) is not PdfString item || names.ForFullName(item.Value) is not { } renamed) continue;
                        several[i] = new PdfString(renamed);
                        changed = true;
                    }
                    break;
            }
        }
        return changed;
    }

    /// <summary>A button's states: the keys of its appearances, and the entries that say which one is on.</summary>
    private static bool RenameStates(PdfDocument document, IReadOnlyList<PdfDictionary> fields, CarrierScrub scrub)
    {
        var appearances = fields.Select(f => f.ResolveDictionary(document, "AP")).OfType<PdfDictionary>()
            .Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>()
            .SelectMany(ap => Appearances.Select(key => ap.ResolveDictionary(document, key)))
            .Where(states => states is not null and not PdfStream).Cast<PdfDictionary>()
            .Distinct(ReferenceEqualityComparer.Instance).Cast<PdfDictionary>().ToList();
        var names = new Names(scrub, appearances.SelectMany(states => states.Keys.Select(key => key.Value)));

        var changed = false;
        foreach (var states in appearances)
            foreach (var state in states.Keys.Select(key => key.Value).ToList())
            {
                if (names.For(state) is not { } name) continue;
                var drawing = states.GetOptional(state)!;
                states.Remove(state);
                states.Set(name, drawing);
                scrub.RecordWhole($"a button's value, now \"{name}\"");
                changed = true;
            }
        foreach (var field in fields)
            foreach (var key in ChosenStates)
            {
                if (document.Resolve(field.GetOptional(key) ?? PdfNull.Instance) is not PdfName state
                    || names.For(state.Value) is not { } name) continue;
                field.Set(key, new PdfName(name));
                changed = true;
            }
        return changed;
    }

    /// <summary>New names that hold no term. The same old name always gets the same new one, and two never meet.</summary>
    private sealed class Names(CarrierScrub scrub, IEnumerable<string?> taken)
    {
        private readonly HashSet<string> _taken = taken.OfType<string>().ToHashSet(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _renamed = new(StringComparer.Ordinal);

        internal string? For(string? name)
        {
            if (name is null or "Off") return null; // the state every button has (Table 229)
            if (_renamed.TryGetValue(name, out var done)) return done;
            if (!scrub.MustGoWhole(name)) return null;
            var stem = scrub.NeutralName("redacted");
            var unique = stem;
            for (var n = 2; !_taken.Add(unique); n++) unique = $"{stem} {n}";
            return _renamed[name] = unique;
        }

        /// <summary>The parts of a full name are joined by points, and each belongs to one field.</summary>
        internal string? ForFullName(string name)
        {
            var renamed = string.Join('.', name.Split('.').Select(part => For(part) ?? part));
            if (scrub.Matches(renamed)) return For(name);
            return renamed == name ? null : renamed;
        }
    }
}
