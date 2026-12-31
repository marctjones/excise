using Excise.Objects.Primitives;

namespace Excise.Redaction;

/// <summary>
/// The fields and comments the running redaction leaves as they are (#2567), on the document's ledger so every
/// scrubber sees them.
/// </summary>
internal sealed class KeptCarriers(IEnumerable<object> keys)
{
    private readonly HashSet<object> _keys = [.. keys];

    /// <summary>Whether <paramref name="dictionary"/> is a kept comment, field or widget.</summary>
    public bool Holds(PdfDictionary dictionary) => _keys.Contains(KeyOf(dictionary));

    /// <summary>
    /// What identifies a dictionary while the document changes: its object number, since the store may parse an
    /// unchanged object again, else the instance.
    /// </summary>
    internal static object KeyOf(PdfDictionary dictionary) =>
        dictionary.ObjectNumber is { } number ? number : dictionary;
}
