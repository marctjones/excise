using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Text.Segmentation;

/// <summary>
/// #2256: a string in a content stream that no operator draws. Readers skip it
/// and no text extractor sees it, but its bytes are in the file, so a term in it
/// survives a redaction that reported success. These strings are:
/// <list type="bullet">
///   <item>an operand outside the window the operator executes
///     (<see cref="ContentStreamWalker.ExecutedWindow"/>): <c>(x) 1 0 0 1 0 0 cm</c>,
///     <c>(x) (Hello) Tj</c>;</item>
///   <item>a string in an operator that takes none: no ISO 32000-2 operator but
///     the text shows and the <c>BDC</c>/<c>DP</c> property list (the
///     <see cref="MarkedContentCarrierScrubber"/>'s) takes a string; a string
///     where a <c>BDC</c> takes its tag is dead too;</item>
///   <item>an inline image parameter under a key §8.9.7 does not define;</item>
///   <item>a string nested in a show's operand that the show does not draw:
///     <c>[(Hello) [(x)]] TJ</c>, <c>[(x)] Tj</c>;</item>
///   <item>operands ended by a keyword that is no operator, or by a stray
///     <c>ID</c>/<c>EI</c>, and operands left at the end of the stream
///     (<see cref="UnexecutedOperands"/>).</item>
/// </list>
///
/// <para>Defined by complement: every string is dead except the one a show
/// draws. A drawn string is never touched here; that is the glyph pipeline's,
/// and masking it would be removal without it.</para>
///
/// <para>A dead string is masked IN PLACE with the policy's replacement, so each
/// operand keeps its slot and type (readers choose operands differently; #2252,
/// #2254). An operator the mask edits is re-serialized, which drops the bytes its
/// source span carried before it; the unexecuted operands among them are written
/// back, masked, with their keyword, so only the term leaves. A comment there
/// goes. Operands at the end of the stream are not written back (nothing
/// executes them, and a re-serialized stream ends at its last operator).</para>
/// </summary>
internal static class UnexecutedOperandScrubber
{
    /// <summary>
    /// Mask the term in every dead string of every content stream in the
    /// document. <paramref name="apply"/> returns the replacement for a value
    /// that holds the term, or null to leave it.
    /// </summary>
    internal static bool ScrubTerm(PdfDocument document, System.Func<string?, string?> apply, out int unreadable)
        => MarkedContentCarrierScrubber.RewriteEveryContentStream(
            document, mayHold: null, content => Mask(content, apply), out unreadable);

    /// <summary>The stream with its dead strings masked, or null when none held the term.</summary>
    internal static ContentStream? Mask(ContentStream content, System.Func<string?, string?> apply)
    {
        var changed = false;
        var result = new List<ContentOperator>(content.Operators.Count);
        foreach (var op in content.Operators)
        {
            var before = MaskUnexecuted(op.UnexecutedBefore, apply, out var beforeChanged);
            var operands = MaskDeadOperands(op, apply, out var operandsChanged);
            if (!beforeChanged && !operandsChanged)
            {
                result.Add(op);
                continue;
            }

            changed = true;
            foreach (var (keyword, masked) in before)
                if (keyword != null) result.Add(new ContentOperator(keyword, masked));
            result.Add(new ContentOperator(op.Name, operands) { InlineImageData = op.InlineImageData });
        }

        // The tail is not written back; dropping it is the scrub.
        MaskUnexecuted(content.UnexecutedTail, apply, out var tailChanged);
        changed |= tailChanged;

        return changed
            ? new ContentStream(result)
            {
                SourceBytes = content.SourceBytes,
                SourceArrayBoundaries = content.SourceArrayBoundaries,
            }
            : null;
    }

    /// <summary>How many strings no operator draws <paramref name="holds"/> accepts (the audit's count).</summary>
    internal static int CountHolding(ContentStream content, System.Func<string, bool> holds)
        => DeadStrings(content).Count(holds);

    /// <summary>The value of every string in <paramref name="content"/> that no operator draws, in stream order.</summary>
    internal static List<string> DeadStrings(ContentStream content)
    {
        var found = new List<string>();
        Mask(content, value => { if (value != null) found.Add(value); return null; });
        return found;
    }

    private static List<(string? Keyword, PdfObject[] Operands)> MaskUnexecuted(
        IReadOnlyList<UnexecutedOperands>? runs, System.Func<string?, string?> apply, out bool changed)
    {
        changed = false;
        var masked = new List<(string?, PdfObject[])>();
        if (runs == null) return masked;
        foreach (var run in runs)
        {
            var operands = new PdfObject[run.Operands.Count];
            for (var i = 0; i < operands.Length; i++)
                operands[i] = MaskObject(run.Operands[i], apply, ref changed);
            masked.Add((run.Keyword, operands));
        }
        return masked;
    }

    private static PdfObject[] MaskDeadOperands(ContentOperator op, System.Func<string?, string?> apply, out bool changed)
    {
        changed = false;
        var operands = new PdfObject[op.Operands.Count];
        // An inline image's parameters: only a key §8.9.7 does not define is a
        // string carrier. /CS may hold an /Indexed lookup string, the image's own.
        if (op.Name == "BI")
        {
            for (var i = 0; i < operands.Length; i++)
            {
                operands[i] = op.Operands[i];
                if (op.Operands[i] is PdfDictionary parameters)
                    foreach (var key in parameters.Keys.Select(k => k.Value).Where(k => !InlineImageKeys.Contains(k)).ToList())
                        parameters[key] = MaskObject(parameters.GetOptional(key)!, apply, ref changed);
            }
            return operands;
        }

        var (start, count) = ContentStreamWalker.ExecutedWindow(op.Name, op.Operands);
        var last = start + count - 1;
        for (var i = 0; i < operands.Length; i++)
        {
            var operand = op.Operands[i];
            var executed = i >= start && i <= last;
            if (executed && i == last && op.Name is "BDC" or "DP" && operand is PdfDictionary)
                operands[i] = operand;   // the property list: the marked-content carrier's
            else if (executed && i == last && op.Name is "Tj" or "'" or "\"" && operand is PdfString)
                operands[i] = operand;   // drawn
            else if (executed && i == last && op.Name == "TJ" && operand is PdfArray shown)
            {
                // Its direct strings are drawn; anything nested is not.
                for (var e = 0; e < shown.Count; e++)
                    if (shown[e] is not PdfString)
                        shown[e] = MaskObject(shown[e], apply, ref changed);
                operands[i] = shown;
            }
            else
                operands[i] = MaskObject(operand, apply, ref changed);
        }
        return operands;
    }

    // ISO 32000-2 Table 91 and its abbreviations (Table 92), and /L (§8.9.7).
    private static readonly HashSet<string> InlineImageKeys = new(System.StringComparer.Ordinal)
    {
        "BPC", "BitsPerComponent", "CS", "ColorSpace", "D", "Decode", "DP", "DecodeParms",
        "F", "Filter", "H", "Height", "IM", "ImageMask", "Intent", "I", "Interpolate",
        "W", "Width", "L", "Length",
    };

    /// <summary>
    /// <paramref name="obj"/> with the term masked in it and in every string it
    /// holds. A string is replaced; an array or dictionary is edited in place
    /// (it belongs to this one parsed operator).
    /// </summary>
    private static PdfObject MaskObject(PdfObject obj, System.Func<string?, string?> apply, ref bool changed)
    {
        switch (obj)
        {
            case PdfString s:
                if (apply(s.Value) is not { } replacement) return s;
                changed = true;
                return new PdfString(replacement);
            case PdfArray array:
                for (var i = 0; i < array.Count; i++)
                    array[i] = MaskObject(array[i], apply, ref changed);
                return array;
            case PdfDictionary dict:
                foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                    dict[key] = MaskObject(dict.GetOptional(key)!, apply, ref changed);
                return dict;
            default:
                return obj;
        }
    }
}
