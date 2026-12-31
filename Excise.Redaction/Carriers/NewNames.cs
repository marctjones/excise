namespace Excise.Redaction.Carriers;

/// <summary>
/// New names for internal names that hold a term. The same old name always gets the same new one, and two never meet.
/// </summary>
/// <param name="scrub">Decides which names hold a term.</param>
/// <param name="taken">The names in use, which a new one must not repeat.</param>
/// <param name="isFixed">Names the PDF format itself gives a meaning; they are never changed.</param>
internal sealed class NewNames(CarrierScrub scrub, IEnumerable<string?> taken, Func<string, bool>? isFixed = null)
{
    private readonly HashSet<string> _taken = taken.OfType<string>().ToHashSet(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _renamed = new(StringComparer.Ordinal);

    /// <summary>Every new name given out so far.</summary>
    internal IReadOnlyCollection<string> Given => _renamed.Values;

    /// <summary>The new name for <paramref name="name"/>, or null when it stays.</summary>
    internal string? For(string? name)
    {
        if (name is null || isFixed?.Invoke(name) == true) return null;
        if (_renamed.TryGetValue(name, out var done)) return done;
        if (!scrub.MustGoWhole(name)) return null;
        var stem = scrub.NeutralName("redacted");
        var unique = stem;
        for (var n = 2; !_taken.Add(unique); n++) unique = $"{stem} {n}";
        return _renamed[name] = unique;
    }

    /// <summary>The parts of a form field's full name are joined by points, and each belongs to one field.</summary>
    internal string? ForFullName(string name)
    {
        var renamed = string.Join('.', name.Split('.').Select(part => For(part) ?? part));
        if (scrub.Matches(renamed)) return For(name);
        return renamed == name ? null : renamed;
    }
}
