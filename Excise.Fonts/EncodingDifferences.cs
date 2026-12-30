using Excise.Core.Primitives;

namespace Excise.Core.Fonts;

/// <summary>
/// The <c>/Differences</c> of a font's encoding dictionary (ISO 32000-2 §9.6.5.1): a code, then the names of the
/// glyphs for it and the codes after it, over and over. Any item may be a reference.
/// </summary>
internal sealed class EncodingDifferences
{
    private EncodingDifferences(List<Entry> entries, bool isDamaged)
    {
        Entries = entries;
        IsDamaged = isDamaged;
    }

    /// <param name="Item">The name as it stands in the array, which may be a reference to it.</param>
    public readonly record struct Entry(int Code, string Name, PdfObject Item);

    /// <summary>In the order of the array. The last of two entries with one code counts.</summary>
    public IReadOnlyList<Entry> Entries { get; }

    /// <summary>
    /// The array has a name without a code, or something that is neither. Readers count codes from 0 and pass over
    /// the rest; an editor cannot tell what other readers make of it.
    /// </summary>
    public bool IsDamaged { get; }

    public static EncodingDifferences Read(Func<PdfObject, PdfObject> resolve, PdfDictionary encoding)
    {
        var entries = new List<Entry>();
        var isDamaged = false;
        if (encoding.GetOptional("Differences") is { } value && resolve(value) is PdfArray array)
        {
            int? next = null;
            foreach (var item in array)
            {
                var resolved = resolve(item);
                if (resolved.TryGetNumber(out var number))
                {
                    next = (int)number;
                }
                else if (resolved is PdfName name)
                {
                    isDamaged |= next is null or < 0;
                    var code = next ?? 0;
                    entries.Add(new Entry(code, name.Value, item));
                    next = unchecked(code + 1);
                }
                else
                {
                    isDamaged = true;
                }
            }
        }
        return new EncodingDifferences(entries, isDamaged);
    }
}
