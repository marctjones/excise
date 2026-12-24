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

/// <summary>
/// Compares the version of a file that one signature covers with the version the next one covers (#2712).
/// </summary>
/// <remarks>
/// Both versions are walked together from the catalog, so an object that was only pointed to in the earlier
/// version and got its content later is found too. Everything has to be the same, except what signing
/// itself writes and what nobody sees on a page: metadata, and evidence for checking the signatures later.
/// Whatever is not known to be harmless counts as an addition.
/// </remarks>
internal sealed class SignedVersionComparer
{
    /// <summary>Catalog entries that change nothing a reader sees (ISO 32000-2 §7.7.2, §12.8.4.3).</summary>
    private static readonly string[] IgnoredInCatalog = ["Metadata", "DSS", "Extensions", "Version", "AcroForm"];

    private const int ReadOnlyField = 1;
    private const int LockedAnnotation = 128 | 512;

    private readonly PdfDocument _earlier;
    private readonly PdfDocument _later;
    private readonly PdfDictionary? _earlierForm;
    private readonly PdfDictionary? _laterForm;
    private readonly HashSet<PdfReference> _visited = [];
    private readonly Stack<(PdfObject Earlier, PdfObject Later)> _pending = new();
    private bool _hasNewBox;

    private SignedVersionComparer(PdfDocument earlier, PdfDocument later)
    {
        _earlier = earlier;
        _later = later;
        _earlierForm = _earlier.Resolve(Value(earlier.Catalog, "AcroForm")) as PdfDictionary;
        _laterForm = _later.Resolve(Value(later.Catalog, "AcroForm")) as PdfDictionary;
    }

    internal static AdditionBeforeNextSignature Compare(
        PdfDocument earlier, PdfDocument later, CancellationToken cancellationToken)
    {
        // Other readers may repair a damaged file into something else.
        if (earlier.WasRepairedToOpen || later.WasRepairedToOpen)
            return AdditionBeforeNextSignature.Other;
        var comparer = new SignedVersionComparer(earlier, later);
        if (!comparer.IsSame(cancellationToken))
            return AdditionBeforeNextSignature.Other;
        return comparer._hasNewBox ? AdditionBeforeNextSignature.SignatureBox : AdditionBeforeNextSignature.None;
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
            return AreSameEntries(earlier, later, ["Annots"]) && HasOnlyNewSignatures(earlier, later, "Annots");

        if (SignedFieldDetector.IsSignatureField(_earlier, earlier)
            && IsNull(_earlier, earlier, "V") && !IsNull(_later, later, "V"))
        {
            // The box was there when the earlier person signed. Its picture stays inside /Rect, which is compared.
            return AreSameEntries(earlier, later, ["V", "AP", "AS", "M", "F", "Ff"])
                && OnlyAdds(earlier, later, "F", LockedAnnotation) && OnlyAdds(earlier, later, "Ff", ReadOnlyField);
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
