using System.Globalization;
using System.Text;

namespace Excise.Copy.Tests;

/// <summary>
/// One copy, scored on each dimension of #2767. There is no single total: a fault
/// in lists must not hide inside a combined number.
/// </summary>
internal sealed class CopyScore
{
    public required CopyFormat Format { get; init; }

    /// <summary>Share of source words that arrived unchanged, 0–1.</summary>
    public required double Words { get; init; }

    public required int WordsMissing { get; init; }
    public required int WordsAdded { get; init; }
    public required int WordsChanged { get; init; }

    /// <summary>Share of source word-pairs that kept their relative order, 0–1.</summary>
    public required double ReadingOrder { get; init; }

    /// <summary>1 minus the share of paragraphs wrongly joined or split.</summary>
    public required double Paragraphs { get; init; }

    /// <summary>List levels and numbers. Null on plain text, which has no list styles.</summary>
    public double? Lists { get; init; }

    /// <summary>Share of source table cells that landed in the same row and column.</summary>
    public required double Tables { get; init; }

    /// <summary>Bold and italic. Null on plain text.</summary>
    public double? BoldItalic { get; init; }

    /// <summary>Links. Null on plain text.</summary>
    public double? Links { get; init; }

    public bool FullMarks =>
        WordsMissing == 0 && WordsAdded == 0 && WordsChanged == 0
        && Words >= 1 && ReadingOrder >= 1 && Paragraphs >= 1 && Tables >= 1
        && (Lists is null or >= 1)
        && (BoldItalic is null or >= 1)
        && (Links is null or >= 1);

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append(Format).Append(": words ").Append(Pct(Words))
            .Append(" (missing ").Append(WordsMissing)
            .Append(", added ").Append(WordsAdded)
            .Append(", changed ").Append(WordsChanged).Append(')')
            .Append(", order ").Append(Pct(ReadingOrder))
            .Append(", paragraphs ").Append(Pct(Paragraphs))
            .Append(", tables ").Append(Pct(Tables));
        if (Lists is { } lists) sb.Append(", lists ").Append(Pct(lists));
        if (BoldItalic is { } style) sb.Append(", bold/italic ").Append(Pct(style));
        if (Links is { } links) sb.Append(", links ").Append(Pct(links));
        return sb.ToString();
    }

    private static string Pct(double value) =>
        (value * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
