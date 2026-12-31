using Excise.Objects.Primitives;

namespace Excise.Redaction.Fields;

/// <summary>
/// #2041 — state one <c>RedactText</c> call carries across its page passes:
/// which appearance streams it has already rewritten. An appearance can be
/// reached more than once (a field matched on two passes, a stream shared by
/// two widgets, a field's widgets on two pages), and a second rewrite of a
/// stream that no longer holds the term finds nothing and would drop the
/// appearance the first one just fixed.
/// </summary>
internal sealed class TermScrubState
{
    /// <summary>Original appearance stream to its rewritten copy; null when it could not be
    /// rewritten (every holder then drops its appearance).</summary>
    public Dictionary<PdfStream, PdfReference?> Rewritten { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The copies this redaction wrote: already free of the term.</summary>
    public HashSet<PdfStream> Clean { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>#2043: down (<c>/D</c>) and rollover (<c>/R</c>) appearances dropped from a
    /// scrubbed widget because they could not be rewritten free of the term, one per widget
    /// and state. <c>RedactText</c> reports them as a removal.</summary>
    public int DroppedStateAppearances { get; set; }

    /// <summary>#2059: normal appearances shown not to draw the term
    /// (<see cref="AppearanceStreamRedactor.ProvablyFree"/>), kept as they are by every widget
    /// that holds them.</summary>
    public HashSet<PdfStream> Free { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>#2059: normal appearances that neither read the term nor could be shown free
    /// of it (an unreadable font, a nested form), so they could not be rewritten.</summary>
    public HashSet<PdfStream> Undecided { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>#2059: widgets of a scrubbed field whose normal appearance (an
    /// <see cref="Undecided"/> stream) was dropped, one per widget. <c>RedactText</c> reports
    /// them as a removal.</summary>
    public int DroppedUndecidedAppearances { get; set; }

    /// <summary>#2369: fields whose stored value was dropped because the field formats it: the page
    /// showed the term, and the value restates it in another form. <c>RedactText</c> reports them.</summary>
    public int DroppedFormattedValues { get; set; }
}
