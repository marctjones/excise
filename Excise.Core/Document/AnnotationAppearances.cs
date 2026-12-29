using Excise.Core.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// The appearances stored with a comment or a form field (§12.5.5): which there are, and which one a
/// reader shows. The one place for both (#2898).
/// </summary>
internal static class AnnotationAppearances
{
    /// <summary>One stored appearance.</summary>
    /// <param name="Stream">What it draws.</param>
    /// <param name="Mode"><c>N</c> for the normal one, <c>R</c> while the pointer is over it, <c>D</c> while it is pressed.</param>
    /// <param name="State">The state it is for, such as <c>Off</c>; null when the mode has only one appearance.</param>
    /// <param name="ObjectNumber">Its object number, 0 when the reference gives none.</param>
    internal readonly record struct Appearance(PdfStream Stream, string Mode, string? State, int ObjectNumber);

    /// <summary>
    /// Every appearance in <paramref name="annotation"/>, shown or not. An entry the specification doesn't
    /// define comes last: no reader shows it, but its text is in the file all the same.
    /// </summary>
    internal static List<Appearance> All(PdfDocument document, PdfDictionary annotation)
    {
        var found = new List<Appearance>();
        if (document.Resolve(annotation.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary modes)
            return found;
        string[] defined = ["N", "R", "D"];
        foreach (var mode in defined.Concat(modes.Keys.Select(key => key.Value).Except(defined)))
        {
            if (modes.GetOptional(mode) is not { } entry) continue;
            switch (document.Resolve(entry))
            {
                case PdfStream only:
                    found.Add(new Appearance(only, mode, null, NumberOf(entry)));
                    break;
                case PdfDictionary states:
                    foreach (var (state, value) in states)
                        if (document.Resolve(value) is PdfStream stream)
                            found.Add(new Appearance(stream, mode, state.Value, NumberOf(value)));
                    break;
            }
        }
        return found;

        static int NumberOf(PdfObject entry) => entry is PdfReference reference ? reference.ObjectNum : 0;
    }

    /// <summary>The appearance a reader paints on the page, or null when it paints none.</summary>
    internal static PdfStream? Shown(PdfDocument document, PdfDictionary annotation) =>
        Shown(document, annotation, out _);

    /// <inheritdoc cref="Shown(PdfDocument, PdfDictionary)"/>
    /// <param name="document">The document.</param>
    /// <param name="annotation">The comment or form field.</param>
    /// <param name="undecided">
    /// True when there are several states and no <c>/AS</c> to pick one. A single state needs none.
    /// </param>
    internal static PdfStream? Shown(PdfDocument document, PdfDictionary annotation, out bool undecided)
    {
        undecided = false;
        if (document.Resolve(annotation.GetOptional("AP") ?? PdfNull.Instance) is not PdfDictionary modes)
            return null;
        switch (document.Resolve(modes.GetOptional("N") ?? PdfNull.Instance))
        {
            case PdfStream only:
                return only;
            case PdfDictionary states when annotation.GetNameOrNull("AS") is { } state:
                return document.Resolve(states.GetOptional(state) ?? PdfNull.Instance) as PdfStream;
            case PdfDictionary states:
                var drawings = states.Values.Select(document.Resolve).OfType<PdfStream>().Take(2).ToList();
                undecided = drawings.Count > 1;
                return drawings.Count == 1 ? drawings[0] : null;
            default:
                return null;
        }
    }
}
