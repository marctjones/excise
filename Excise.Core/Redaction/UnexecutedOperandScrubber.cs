using System.Collections.Generic;
using System.Linq;
using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Redaction;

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
/// <para>#2257: three more values hold text that nothing executes. A NAME in
/// one of those dead places (and a key of a dead dictionary) is masked like a
/// string; a name an operator executes is not, since it names a resource. A
/// keyword that is no operator and holds the term is dropped with its own
/// operands: masked, it could spell a real operator (<c>TSECRETj</c>), and
/// dropped alone, its operands would pass to the next operator, which the
/// keyword had cut them off from. A comment holding the term is dropped: the
/// operator whose span carries it is re-serialized.</para>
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
        // The tail is not written back; dropping it is the scrub. The writer
        // copies a stream whose operators are all unchanged WHOLE, tail
        // included when it is blank or comments (#2257), so a tail that held
        // the term also re-serializes the last operator.
        MaskUnexecuted(content.UnexecutedTail, apply, out var tailChanged);
        var changed = tailChanged;

        var result = new List<ContentOperator>(content.Operators.Count);
        for (var i = 0; i < content.Operators.Count; i++)
        {
            var op = content.Operators[i];
            var before = MaskUnexecuted(op.UnexecutedBefore, apply, out var beforeChanged);
            var operands = MaskDeadOperands(op, apply, out var operandsChanged);
            var lastBeforeChangedTail = tailChanged && i == content.Operators.Count - 1;
            if (!beforeChanged && !operandsChanged && !lastBeforeChangedTail)
            {
                result.Add(op);
                continue;
            }

            changed = true;
            foreach (var (keyword, masked) in before)
                if (keyword != null) result.Add(new ContentOperator(keyword, masked));
            result.Add(new ContentOperator(op.Name, operands) { InlineImageData = op.InlineImageData });
        }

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
            if (run.Skipped is { } skipped)
            {
                // Never written back: a re-serialized operator drops it.
                changed |= SkippedHoldsTerm(skipped, apply);
                continue;
            }

            var operands = new PdfObject[run.Operands.Count];
            for (var i = 0; i < operands.Length; i++)
                operands[i] = MaskObject(run.Operands[i], apply, ref changed, names: true);
            var keyword = run.Keyword;
            if (keyword is not (null or "ID" or "EI") && apply(keyword) != null)
            {
                changed = true;
                keyword = null;   // dropped, and its operands with it
            }
            masked.Add((keyword, operands));
        }
        return masked;
    }

    /// <summary>
    /// Whether skipped bytes (a comment after its <c>%</c>, or a dropped token)
    /// hold the term, read as Latin-1 and, when they are not ASCII, as UTF-8.
    /// </summary>
    private static bool SkippedHoldsTerm(byte[] skipped, System.Func<string?, string?> apply)
    {
        var body = skipped.AsSpan(skipped.Length > 0 && skipped[0] == (byte)'%' ? 1 : 0);
        return TextHolds(body, value => apply(value) != null);
    }

    // One reading per value, so the audit counts it once: UTF-8 when the bytes
    // are valid UTF-8 (ASCII included), else Latin-1. An ASCII term matches
    // either way.
    private static bool TextHolds(System.ReadOnlySpan<byte> bytes, System.Func<string, bool> holds) =>
        holds(System.Text.Unicode.Utf8.IsValid(bytes)
            ? System.Text.Encoding.UTF8.GetString(bytes)
            : System.Text.Encoding.Latin1.GetString(bytes));

    /// <summary>
    /// The backstop: how many content streams still hold the term in their
    /// bytes, read as Latin-1 and UTF-8, after the scrub. A shape this scrubber
    /// does not reach (a resource name, a marked-content tag, a malformed hex
    /// string, a number) is then reported, never reported clean.
    /// </summary>
    /// <param name="document">The document.</param>
    /// <param name="holds">Whether a text holds the term.</param>
    internal static int CountStreamsHolding(PdfDocument document, System.Func<string, bool> holds)
    {
        var count = 0;
        MarkedContentCarrierScrubber.RewriteEveryContentStream(document, bytes =>
        {
            if (TextHolds(bytes, holds)) count++;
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
        MarkedContentCarrierScrubber.RewriteEveryContentStream(document, bytes => TextHolds(bytes, holds), content =>
        {
            if (TextHolds(new ContentStreamWriter().Write(WithoutDrawnText(content)), holds)) count++;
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
                    {
                        // A key holding the term goes with its value: masked, it
                        // could spell a key the image reads (/WSECRET -> /W).
                        if (apply(key) != null)
                        {
                            changed = true;
                            parameters.Remove(key);
                            continue;
                        }
                        parameters[key] = MaskObject(parameters.GetOptional(key)!, apply, ref changed, names: true);
                    }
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
                        shown[e] = MaskObject(shown[e], apply, ref changed, names: true);
                operands[i] = shown;
            }
            else
                // A name in a slot that takes one names a resource or a tag;
                // any other name is dead (#2257).
                operands[i] = MaskObject(operand, apply, ref changed,
                    names: !(executed && operand is PdfName && TakesName(op.Name, i - start, count)));
        }
        return operands;
    }

    /// <summary>
    /// Whether operand <paramref name="slot"/> of an executed window of
    /// <paramref name="count"/> takes a name (ISO 32000-2 Tables 57, 58, 74, 77,
    /// 352): a resource, a colour space, a rendering intent or a marked-content
    /// tag or property list. Masking one would break what it names.
    /// </summary>
    private static bool TakesName(string op, int slot, int count) => op switch
    {
        "Tf" or "Do" or "gs" or "cs" or "CS" or "sh" or "ri" or "BMC" or "MP" => slot == 0,
        "BDC" or "DP" => slot is 0 or 1,
        "scn" or "SCN" => slot == count - 1,
        _ => false,
    };

    // ISO 32000-2 Table 91 and its abbreviations (Table 92), and /L (§8.9.7).
    private static readonly HashSet<string> InlineImageKeys = new(System.StringComparer.Ordinal)
    {
        "BPC", "BitsPerComponent", "CS", "ColorSpace", "D", "Decode", "DP", "DecodeParms",
        "F", "Filter", "H", "Height", "IM", "ImageMask", "Intent", "I", "Interpolate",
        "W", "Width", "L", "Length",
    };

    /// <summary>
    /// <paramref name="obj"/> with the term masked in it and in every string it
    /// holds, and, when <paramref name="names"/> (a dead place, #2257), in every
    /// name and dictionary key. A string or name is replaced; an array or
    /// dictionary is edited in place (it belongs to this one parsed operator).
    /// </summary>
    private static PdfObject MaskObject(PdfObject obj, System.Func<string?, string?> apply, ref bool changed, bool names)
    {
        switch (obj)
        {
            case PdfString s:
                if (apply(s.Value) is not { } replacement) return s;
                changed = true;
                return new PdfString(replacement);
            case PdfName n when names:
                if (apply(n.Value) is not { } renamed) return n;
                changed = true;
                return new PdfName(renamed);
            case PdfArray array:
                for (var i = 0; i < array.Count; i++)
                    array[i] = MaskObject(array[i], apply, ref changed, names);
                return array;
            case PdfDictionary dict:
                foreach (var key in dict.Keys.Select(k => k.Value).ToList())
                {
                    var value = MaskObject(dict.GetOptional(key)!, apply, ref changed, names);
                    if (names && apply(key) is { } renamedKey)
                    {
                        changed = true;
                        dict.Remove(key);
                        dict[renamedKey] = value;
                    }
                    else
                        dict[key] = value;
                }
                return dict;
            default:
                return obj;
        }
    }
}
