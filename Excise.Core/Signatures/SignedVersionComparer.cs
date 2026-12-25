using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Signatures;

/// <summary>What was added to a file after one signature and up to the next, besides the next signature itself.</summary>
internal enum AdditionBeforeNextSignature
{
    None,

    /// <summary>Only the box the next signer put on a page. It can hide or imitate what was signed before.</summary>
    SignatureBox,

    /// <summary>Anything else, harmless or not.</summary>
    Other,
}

/// <summary>What the next signer signed that this one did not (#2712, #2719).</summary>
/// <param name="FilledIn">The fields that were empty and got an answer.</param>
/// <param name="ChangedAnswers">The fields that already showed something and now have another answer.</param>
/// <param name="IsFillingAllowed">Whether a signer said that the form may be filled in.</param>
internal sealed record ChangesBeforeNextSignature(
    AdditionBeforeNextSignature Addition,
    IReadOnlyList<string> FilledIn,
    IReadOnlyList<string> ChangedAnswers,
    bool IsFillingAllowed)
{
    /// <summary>What a signer had allowed; None also when the versions could not be compared (#2714).</summary>
    internal ChangeLimit Limit { get; init; }

    /// <summary>The name of the signer who set <see cref="Limit"/>, if known.</summary>
    internal string? LimitedBy { get; init; }

    /// <summary>What was added is known to go beyond <see cref="Limit"/>.</summary>
    internal bool BreaksLimit => Limit switch
    {
        ChangeLimit.NoChanges => Addition != AdditionBeforeNextSignature.None,
        ChangeLimit.FillingAndSigning => Addition == AdditionBeforeNextSignature.Other,
        _ => false,
    };

    /// <summary>Nothing a reader sees was added. Only true of versions that were compared.</summary>
    internal bool IsInvisible => Addition == AdditionBeforeNextSignature.None && FilledIn.Count == 0 && ChangedAnswers.Count == 0;

    internal static ChangesBeforeNextSignature None { get; } = new(AdditionBeforeNextSignature.None, [], [], false);

    internal static ChangesBeforeNextSignature Other { get; } = None with { Addition = AdditionBeforeNextSignature.Other };
}

/// <summary>
/// Compares the version of a file that one signature covers with the version the next one covers (#2712).
/// </summary>
/// <remarks>
/// Both versions are walked together from the catalog, so an object that was only pointed to in the earlier
/// version and got its content later is found too. Everything has to be the same, except what signing
/// itself writes and what nobody sees on a page: metadata, and evidence for checking the signatures later.
/// Answers in fields that no signer locked are listed instead: they stay inside boxes that were signed.
/// Whatever is not known to be harmless counts as an addition.
/// </remarks>
internal sealed class SignedVersionComparer
{
    /// <summary>
    /// Catalog entries that change nothing a reader sees (ISO 32000-2 §7.7.2, §12.8.4.3). The document's
    /// properties belong in the trailer, but some software names them here too and dates them (#2718).
    /// </summary>
    private static readonly string[] IgnoredInCatalog = ["Metadata", "DSS", "Extensions", "Version", "Info", "AcroForm"];

    /// <summary>
    /// What signing writes into a box, with its look. <c>/CA</c> is its opacity (§12.5.2) and
    /// <c>/NumberOfPage</c> a private entry of SecCommerce's software (#2718). The two flags are checked apart.
    /// </summary>
    private static readonly string[] IgnoredInSignedBox = ["V", "AP", "AS", "M", "CA", "NumberOfPage", "F", "Ff"];

    private const int ReadOnlyField = 1;
    /// <summary>ReadOnly, Locked and LockedContents (§12.5.3): what software sets on the box it signed (#2718).</summary>
    private const int LockedAnnotation = 64 | 128 | 512;

    private readonly PdfDocument _earlier;
    private readonly PdfDocument _later;
    private readonly PdfDictionary? _earlierForm;
    private readonly PdfDictionary? _laterForm;
    private readonly HashSet<PdfReference> _visited = [];
    private readonly Stack<(PdfObject Earlier, PdfObject Later)> _pending = new();
    private readonly Dictionary<PdfDictionary, string?> _answered = new(ReferenceEqualityComparer.Instance);
    private readonly List<string> _filledIn = [];
    private readonly List<string> _changedAnswers = [];
    private readonly SigningRules _rules;
    private bool _hasNewBox;

    private SignedVersionComparer(PdfDocument earlier, PdfDocument later)
    {
        _earlier = earlier;
        _later = later;
        _earlierForm = _earlier.Resolve(Value(earlier.Catalog, "AcroForm")) as PdfDictionary;
        _laterForm = _later.Resolve(Value(later.Catalog, "AcroForm")) as PdfDictionary;
        _rules = SigningRules.For(earlier);
        FindAnswers();
    }

    internal static ChangesBeforeNextSignature Compare(
        PdfDocument earlier, PdfDocument later, CancellationToken cancellationToken)
    {
        // Other readers may repair a damaged file into something else.
        if (earlier.WasRepairedToOpen || later.WasRepairedToOpen)
            return ChangesBeforeNextSignature.Other;
        var comparer = new SignedVersionComparer(earlier, later);
        var changes = !comparer.IsSame(cancellationToken)
            ? ChangesBeforeNextSignature.Other
            : new ChangesBeforeNextSignature(
                comparer._hasNewBox ? AdditionBeforeNextSignature.SignatureBox : AdditionBeforeNextSignature.None,
                comparer._filledIn, comparer._changedAnswers, comparer._rules.SaysFillingIsAllowed);
        return comparer._rules.Limits is var (limit, by) ? changes with { Limit = limit, LimitedBy = by } : changes;
    }

    /// <summary>
    /// Find the fields with another answer that no signer locked. Their dictionaries and boxes may differ
    /// in the answer and its picture, which a reader draws inside the box; the rest is compared as usual.
    /// </summary>
    private void FindAnswers()
    {
        var later = new Dictionary<string, PdfDictionary>(StringComparer.Ordinal);
        foreach (var (field, name, _) in SignedFieldDetector.Fields(_later))
        {
            if (field.ContainsKey("T"))
                later.TryAdd(name, field);
        }

        foreach (var (field, name, _) in SignedFieldDetector.Fields(_earlier))
        {
            var type = SignedFieldDetector.TypeOf(_earlier, field);
            if (!field.ContainsKey("T") || !later.Remove(name, out var now)
                || type is not ("Tx" or "Ch" or "Btn") || _rules.RefusalToFill(name) != null)
                continue;
            var before = Answer(_earlier, field);
            if (before == Answer(_later, now))
                continue;

            var boxes = BoxesOf(field).ToList();
            foreach (var part in boxes.Prepend(field))
                _answered.TryAdd(part, type);
            var isEmpty = type == "Btn" ? before is "" or "Off" : before.Length == 0 && !boxes.Exists(ShowsSomething);
            (isEmpty ? _filledIn : _changedAnswers).Add(
                _earlier.Resolve(Value(field, "TU")) is PdfString { Value: { Length: > 0 } label } ? label : name);
        }
    }

    private static string Answer(PdfDocument document, PdfDictionary field) => Text(document, document.Resolve(Value(field, "V")));

    private static string Text(PdfDocument document, PdfObject value) => value switch
    {
        PdfNull => "",
        PdfString s => s.Value,
        PdfName n => n.Value,
        PdfArray several => string.Join('\n', several.Select(item => Text(document, document.Resolve(item)))),
        PdfStream text => System.Text.Encoding.Latin1.GetString(text.DecodedData),
        _ => value.ToString() ?? "",
    };

    /// <summary>A field's boxes: itself, or the kids that are no fields of their own (§12.7.4.1).</summary>
    private IEnumerable<PdfDictionary> BoxesOf(PdfDictionary field) =>
        _earlier.Resolve(Value(field, "Kids")) is PdfArray kids
            ? kids.Select(_earlier.Resolve).OfType<PdfDictionary>().Where(kid => !kid.ContainsKey("T"))
            : [field];

    /// <summary>
    /// Whether an empty field's box has something in it anyway. Whoever signed saw that, so another
    /// answer is a change.
    /// </summary>
    private bool ShowsSomething(PdfDictionary box)
    {
        if (_earlier.Resolve(Value(box, "AP")) is not PdfDictionary appearance)
            return false;
        return _earlier.Resolve(Value(appearance, "N")) is PdfStream picture
            && new Content.ContentStreamParser(picture.DecodedData) { ComputeOperatorMetadata = false }.Parse().Operators
                .Any(o => o.Name is "Tj" or "TJ" or "'" or "\"" or "Do" or "sh" or "BI" or "EI");
    }

    private bool IsSame(CancellationToken cancellationToken)
    {
        if (_earlierForm == null || _laterForm == null)
            return false;
        _pending.Push((_earlier.Catalog, _later.Catalog));
        _pending.Push((_earlierForm, _laterForm));
        while (_pending.TryPop(out var pair))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsSameObject(pair.Earlier, pair.Later))
                return false;
        }
        return true;
    }

    /// <summary>Compare two objects, and leave what they hold for later.</summary>
    private bool IsSameObject(PdfObject earlier, PdfObject later)
    {
        switch (earlier, later)
        {
            case (PdfReference a, PdfReference b):
                // An addition to the end of a file keeps the object numbers.
                if (a != b)
                    return false;
                if (_visited.Add(a))
                    _pending.Push((_earlier.Resolve(a), _later.Resolve(b)));
                return true;
            case (PdfStream a, PdfStream b):
                return a.EncodedData.AsSpan().SequenceEqual(b.EncodedData) && AreSameEntries(a, b, []);
            case (PdfStream, _) or (_, PdfStream):
                return false;
            case (PdfDictionary a, PdfDictionary b):
                return IsSameDictionary(a, b);
            case (PdfArray a, PdfArray b):
                return a.Count == b.Count && StartsWith(a, b);
            case (PdfNull, PdfNull):
                return true;
            default:
                return earlier.Equals(later);
        }
    }

    private bool IsSameDictionary(PdfDictionary earlier, PdfDictionary later)
    {
        if (ReferenceEquals(earlier, _earlier.Catalog))
            return ReferenceEquals(later, _later.Catalog) && AreSameEntries(earlier, later, IgnoredInCatalog);
        if (ReferenceEquals(earlier, _earlierForm))
        {
            return ReferenceEquals(later, _laterForm)
                && AreSameEntries(earlier, later, ["SigFlags", "Fields"]) && HasOnlyNewSignatures(earlier, later, "Fields");
        }
        if (earlier.GetNameOrNull("Type") == "Page")
            return AreSameEntries(earlier, later, ["Annots", "LastModified"]) && HasOnlyNewSignatures(earlier, later, "Annots");

        if (SignedFieldDetector.IsSignatureField(_earlier, earlier)
            && IsNull(_earlier, earlier, "V") && !IsNull(_later, later, "V"))
        {
            // The box was there when the earlier person signed. Its picture stays inside /Rect, which is compared.
            return AreSameEntries(earlier, later, IgnoredInSignedBox)
                && OnlyAdds(earlier, later, "F", LockedAnnotation) && OnlyAdds(earlier, later, "Ff", ReadOnlyField);
        }

        if (_answered.TryGetValue(earlier, out var type))
        {
            // A button's pictures were there before; the answer only chooses one.
            string[] answer = type == "Btn" ? ["V", "AS", "M", "Ff"] : ["V", "AP", "RV", "I", "M", "Ff"];
            return AreSameEntries(earlier, later, answer) && OnlyAdds(earlier, later, "Ff", ReadOnlyField);
        }

        // Signing may lock the form's other fields (§12.7.5.5).
        if (earlier.ContainsKey("FT") || earlier.ContainsKey("T"))
            return AreSameEntries(earlier, later, ["Ff"]) && OnlyAdds(earlier, later, "Ff", ReadOnlyField);
        return AreSameEntries(earlier, later, []);
    }

    private bool AreSameEntries(PdfDictionary earlier, PdfDictionary later, string[] ignored)
    {
        foreach (var key in earlier.Keys.Concat(later.Keys).Select(k => k.Value).Distinct().Except(ignored))
        {
            if (!IsSameObject(Value(earlier, key), Value(later, key)))
                return false;
        }
        return true;
    }

    /// <summary>Whether a list has all it had, in the same order, and after that only signatures.</summary>
    private bool HasOnlyNewSignatures(PdfDictionary earlier, PdfDictionary later, string key)
    {
        var before = _earlier.Resolve(Value(earlier, key)) as PdfArray ?? [];
        var after = _later.Resolve(Value(later, key)) as PdfArray ?? [];
        return after.Count >= before.Count && StartsWith(before, after)
            && after.Skip(before.Count).All(item => _later.Resolve(item) is PdfDictionary added && IsNewSignature(added));
    }

    private bool StartsWith(PdfArray earlier, PdfArray later)
    {
        for (var i = 0; i < earlier.Count; i++)
        {
            if (!IsSameObject(earlier[i], later[i]))
                return false;
        }
        return true;
    }

    private bool IsNewSignature(PdfDictionary field)
    {
        if (field.GetNameOrNull("Subtype") != "Widget" || field.GetNameOrNull("FT") != "Sig" || IsNull(_later, field, "V")
            || field.ContainsKey("Kids") || field.ContainsKey("Parent") || field.ContainsKey("A") || field.ContainsKey("AA"))
            return false;
        _hasNewBox |= !HasNoArea(field);
        return true;
    }

    private bool HasNoArea(PdfDictionary field)
    {
        if (_later.Resolve(Value(field, "Rect")) is not PdfArray { Count: 4 } rect)
            return false;
        var sides = rect.Select(_later.Resolve)
            .Select(n => n switch { PdfInteger i => i.Value, PdfReal r => r.Value, _ => double.NaN }).ToList();
        return sides[0] == sides[2] || sides[1] == sides[3];
    }

    private bool OnlyAdds(PdfDictionary earlier, PdfDictionary later, string key, int flags)
    {
        var before = Flags(_earlier, earlier, key);
        var after = Flags(_later, later, key);
        return before != null && after != null && (before | (after & flags)) == after;
    }

    /// <summary>Zero when missing, as the specification says; null for something that is no number.</summary>
    private static long? Flags(PdfDocument document, PdfDictionary dictionary, string key) =>
        document.Resolve(Value(dictionary, key)) switch { PdfNull => 0, PdfInteger i => i.Value, _ => null };

    private static bool IsNull(PdfDocument document, PdfDictionary dictionary, string key) =>
        document.Resolve(Value(dictionary, key)) is PdfNull;

    private static PdfObject Value(PdfDictionary dictionary, string key) => dictionary.GetOptional(key) ?? PdfNull.Instance;
}

/// <summary>The first bytes of a file as a file of its own: the version one signature covers.</summary>
internal sealed class SignedVersionStream(string path, long length) : Stream
{
    // The file can be saved over or renamed while it is read.
    private readonly FileStream _file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => length;

    public override long Position { get => _file.Position; set => _file.Position = value; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer) =>
        _file.Read(buffer[..(int)Math.Clamp(length - _file.Position, 0, buffer.Length)]);

    public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
    {
        SeekOrigin.Begin => offset,
        SeekOrigin.Current => Position + offset,
        _ => length + offset,
    };

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _file.Dispose();
        base.Dispose(disposing);
    }
}
