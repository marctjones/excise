using System.Text;
using Excise.Content.Text;
using Excise.Content.Text.Search;

namespace Excise.Redaction.Carriers;

/// <summary>
/// The per-carrier scrub decision, in one place (#1188). Each carrier walker
/// asks this what to write instead of cutting the term itself, so
/// <see cref="CarrierScrubMode"/> cannot be honoured in one carrier and
/// forgotten in another.
/// </summary>
internal sealed class CarrierScrub
{
    private readonly IReadOnlyList<string> _terms;

    internal CarrierScrub(
        IReadOnlyList<string> terms, MatchRules rules, CarrierScrubMode mode)
    {
        _terms = terms;
        Rules = rules;
        Mode = mode;
    }

    internal CarrierScrubMode Mode { get; }

    /// <summary>True once any value in this carrier was seen to hold a term.</summary>
    internal bool TermFound { get; private set; }

    /// <summary>Why part of this carrier could not be examined or scrubbed; the row reports it.</summary>
    internal string? Unexamined { get; set; }

    /// <summary>
    /// Record a hit a carrier detected its own way (XFA parses XML rather
    /// than reading string-keyed values).
    /// </summary>
    internal void MarkTermFound() => TermFound = true;

    internal IReadOnlyList<string> Terms => _terms;

    /// <summary>The rules the redaction matched the terms by.</summary>
    internal MatchRules Rules { get; }

    /// <summary>Does <paramref name="value"/> hold a term, by this redaction's own rule? Records nothing.</summary>
    internal bool Matches(string? value) => TermMatch.Holds(value, _terms, Rules);

    /// <summary>Does <paramref name="value"/> hold a term? Records the hit.</summary>
    internal bool Hits(string? value)
    {
        if (!Matches(value)) return false;
        TermFound = true;
        return true;
    }

    private readonly List<string> _removedWhole = [];

    /// <summary>Where each link address, internal name or script was removed whole.</summary>
    internal IReadOnlyList<string> RemovedWhole => _removedWhole;

    /// <summary>Record one value removed whole. <paramref name="place"/> must not repeat the value.</summary>
    internal void RecordWhole(string place) => _removedWhole.Add(place);

    /// <summary>
    /// Does <paramref name="value"/> hold a term, and may it be changed? For a value that follows a known pattern
    /// and so goes whole under every mode that changes anything.
    /// </summary>
    internal bool MustGoWhole(string? value) => Hits(value) && Mode != CarrierScrubMode.ReportOnly;

    /// <summary><paramref name="name"/>, or another when a term is in it, which it would put back.</summary>
    internal string NeutralName(string name) => !Matches(name) ? name : Matches("removed") ? "x" : "removed";

    /// <summary>
    /// What should replace <paramref name="value"/>? False means write
    /// nothing — either no match, or the mode forbids modifying.
    /// <paramref name="replacement"/> is empty when the whole value goes;
    /// each call site already knows what "empty" means for its key (remove
    /// it, or substitute a placeholder).
    /// </summary>
    internal bool TryApply(string? value, out string replacement, bool trim = true)
    {
        replacement = value ?? string.Empty;
        if (!Hits(value) || Mode == CarrierScrubMode.ReportOnly) return false;

        // Strip cuts the term out (TermMatch.Mask); RemoveWhole drops the value.
        replacement = Mode == CarrierScrubMode.Strip
            ? TermMatch.Mask(value!, _terms, Rules)!
            : string.Empty;
        if (trim) replacement = replacement.Trim();
        return true;
    }

    /// <summary>
    /// <see cref="TryApply"/> for XML text, where a letter can be written as a character code (#2657).
    /// Everything outside the cut stays as it was written.
    /// </summary>
    internal bool TryApplyXml(string xml, out string replacement)
    {
        var cut = TryApply(xml, out replacement);
        if (MarkupText.Decode(replacement) is not { Text: var text, Offsets: var offsets } || !Hits(text) || Mode == CarrierScrubMode.ReportOnly)
            return cut;

        var source = replacement;
        var masked = Mode == CarrierScrubMode.Strip
            ? TermMatch.Mask(text, _terms, Rules)! : string.Empty;
        // A cut only takes characters out, so what is left is found in order in the text, each with its source.
        var kept = new StringBuilder(source.Length);
        var at = 0;
        for (var i = 0; i < text.Length && at < masked.Length; i++)
        {
            if (text[i] != masked[at]) continue;
            kept.Append(source, offsets[i], offsets[i + 1] - offsets[i]);
            at++;
        }
        replacement = at == masked.Length ? kept.ToString() : string.Empty;
        return true;
    }
}

