using System.Collections.Generic;
using System.Linq;
using Excise.Content;
using Excise.Core.Document;
using Excise.Objects.Primitives;

namespace Excise.Redaction.Carriers;

/// <summary>
/// Masks a term in the strings of a content stream that no operator draws (<see cref="UndrawnStrings"/>, #2256),
/// and counts the streams that still hold it afterwards.
/// </summary>
internal static class UnexecutedOperandScrubber
{
    /// <summary>
    /// Mask the term in every dead string of every content stream in the
    /// document. <paramref name="apply"/> returns the replacement for a value
    /// that holds the term, or null to leave it.
    /// </summary>
    internal static bool ScrubTerm(PdfDocument document, System.Func<string?, string?> apply, out int unreadable)
        => DocumentContentStreams.Rewrite(
            document, mayHold: null, content => UndrawnStrings.Mask(content, apply), out unreadable);

    /// <summary>
    /// The backstop: how many content streams still hold the term in their
    /// bytes, read as Latin-1 and UTF-8, after the scrub. A shape this scrubber
    /// does not reach (a resource name, a malformed hex
    /// string, a number) is then reported, never reported clean.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="holds">Whether a text holds the term.</param>
    internal static int CountStreamsHolding(PdfDocument document, System.Func<string, bool> holds)
    {
        var count = 0;
        DocumentContentStreams.Rewrite(document, bytes =>
        {
            if (UndrawnStrings.TextHolds(bytes, holds)) count++;
            return false;
        }, _ => null, out _);
        return count;
    }

    /// <summary>
    /// <see cref="CountStreamsHolding"/> when the reviewer kept matches (#2567): the drawn strings then hold
    /// the term on purpose, so a stream counts only when something else in it does. That takes parsing the
    /// stream, and one that cannot be read counts too.
    /// </summary>
    internal static int CountStreamsHoldingOutsideDrawnText(PdfDocument document, System.Func<string, bool> holds)
    {
        var count = 0;
        DocumentContentStreams.Rewrite(document, bytes => UndrawnStrings.TextHolds(bytes, holds), content =>
        {
            if (UndrawnStrings.TextHolds(new ContentStreamWriter().Write(WithoutDrawnText(content)), holds)) count++;
            return null;
        }, out var unreadable);
        return count + unreadable;
    }

    /// <summary><paramref name="content"/> with every string a show draws emptied.</summary>
    private static ContentStream WithoutDrawnText(ContentStream content) =>
        new(content.Operators.Select(op =>
        {
            if (op.Name is not ("Tj" or "TJ" or "'" or "\"") || op.Operands.Count == 0) return op;
            var operands = op.Operands.ToArray();
            operands[^1] = operands[^1] switch
            {
                PdfString => new PdfString(""),
                PdfArray shown => new PdfArray(shown.Select(e => e is PdfString ? new PdfString("") : e)),
                var other => other,
            };
            return new ContentOperator(op.Name, operands);
        }).ToList());
}
