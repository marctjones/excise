using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Primitives;

namespace Excise.Core.Safety;

/// <summary>
/// Reads every object of the file: data that doesn't unpack or never ends, content that is in another file, and
/// drawings that repeat each other. It takes about as long as reading the file, so only the command line does it.
/// Pictures are not unpacked.
/// </summary>
internal sealed class StoredDataCheck(
    PdfDocument document, SafetyFindings findings, AttachmentCheck attachments, CancellationToken cancellationToken)
{
    /// <summary>Ordinary data shrinks 2 to 20 times; the most Flate can do is about 1000.</summary>
    private const int UnusualRatio = 200;
    private const long HugeBytes = 128L * 1024 * 1024;

    /// <summary>A drawing that repeats others more often than this is never finished.</summary>
    private const long MaxDrawings = 1_000_000;
    private const int MaxNesting = 200;
    private const int MaxDrawingBytes = 16 * 1024 * 1024;

    /// <summary>The drawings that name others: by object number, each name and the number it stands for.</summary>
    private readonly Dictionary<int, Dictionary<string, int>> _drawings = [];
    private readonly Dictionary<int, long> _drawingCounts = [];
    private long _unusualBytes;
    private int _damaged;
    private bool _isHuge;

    public void Run()
    {
        var hasUnreadable = false;
        foreach (var number in document.SnapshotInUseObjectNumbers())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = document.ResolveUndecoded(new PdfReference(number, 0));
            hasUnreadable |= value is PdfNull;
            // Attached somewhere no page or list leads to.
            attachments.Add(value, page: null);
            if (value is not PdfStream stream)
                continue;
            Elsewhere(stream);
            if (stream.GetDirectNameOrNull("Subtype") == "Form")
                Remember(number, stream);
            if (!document.IsLocked(stream) && stream.GetDirectNameOrNull("Subtype") != "Image")
                Unpack(stream);
        }

        if (_damaged > 0)
            findings.Add(SafetyFindingKind.DamagedData, count: _damaged);
        // Objects that nothing uses may well be broken, so ask only about the others.
        if (hasUnreadable && document.CountUnreadableObjects() is > 0 and var unreadable)
            findings.Add(SafetyFindingKind.UnreadableObjects, count: unreadable);
        if (_drawings.Keys.Any(number => CountDrawings(number, 0) > MaxDrawings))
            findings.Add(SafetyFindingKind.RepeatedDrawing);
    }

    /// <summary>The stream's data, or the page that a form stands for, is in another file (7.3.8.2, 8.10.4).</summary>
    private void Elsewhere(PdfStream stream)
    {
        var name = OutsideName.OfFile(document, stream.GetOptional("F"))
            ?? OutsideName.OfFile(document, stream.ResolveDictionary(document, "Ref")?.GetOptional("F"));
        if (name != null)
            findings.Add(SafetyFindingKind.ContentFromElsewhere, name);
    }

    private void Unpack(PdfStream stream)
    {
        // One is enough to know, and each more could take seconds.
        if (_isHuge || !stream.IsFiltered)
            return;
        var wasUnpacked = stream.IsDecoded;
        var isHuge = stream.DecodesToMoreThan(HugeBytes);
        if (!isHuge && !stream.TryEnsureDecoded())
        {
            // Unpacking is refused only past the limit for one stream, which data inside other data can reach.
            if (stream.DecodeFailureReason?.Contains("decode ceiling", StringComparison.Ordinal) == true)
                isHuge = true;
            else if (stream.EncodedData.Length > 0 && !stream.Filters.Any(IsPictureFilter))
                _damaged++;
        }
        var unpacked = isHuge ? HugeBytes : stream.IsDecoded ? stream.DecodedData.LongLength : 0;
        if (unpacked / UnusualRatio > stream.EncodedData.LongLength)
            _unusualBytes += unpacked;
        _isHuge = isHuge || _unusualBytes >= HugeBytes;
        if (_isHuge)
            findings.Add(SafetyFindingKind.HugeData, $"{HugeBytes / (1024 * 1024)}");
        if (!wasUnpacked)
            stream.TryReleaseDecoded();
    }

    /// <summary>These stay packed outside a picture, which says nothing about damage.</summary>
    private static bool IsPictureFilter(string filter) =>
        filter is "DCTDecode" or "DCT" or "JPXDecode" or "JBIG2Decode" or "CCITTFaxDecode" or "CCF";

    private void Remember(int number, PdfStream drawing)
    {
        if (drawing.ResolveDictionary(document, "Resources")?.ResolveDictionary(document, "XObject") is not { } used)
            return;
        var others = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, value) in used)
            if (value is PdfReference reference)
                others[name.Value] = reference.ObjectNum;
        _drawings[number] = others;
    }

    /// <summary>How many drawings are made for one of <paramref name="number"/>, no more than just past the limit.</summary>
    private long CountDrawings(int number, int depth)
    {
        if (!_drawings.TryGetValue(number, out var others) || !others.Values.Any(_drawings.ContainsKey))
            return 1;
        if (_drawingCounts.TryGetValue(number, out var known))
            return known;
        if (depth > MaxNesting)
            return MaxDrawings + 1;

        cancellationToken.ThrowIfCancellationRequested();
        // A drawing inside itself ends in some readers after one round and in others never. It counts once.
        _drawingCounts[number] = 1;
        long count = 1;
        if (document.ResolveUndecoded(new PdfReference(number, 0)) is PdfStream drawing && !drawing.DecodesToMoreThan(MaxDrawingBytes))
        {
            var content = new ContentStreamParser(drawing.DecodedDataOrEmpty) { ComputeOperatorMetadata = false }.Parse(cancellationToken);
            foreach (var operation in content.Operators)
            {
                if (operation is { Name: "Do", Operands: [PdfName name] } && others.TryGetValue(name.Value, out var other))
                    count += CountDrawings(other, depth + 1);
                if (count > MaxDrawings)
                    break;
            }
            drawing.TryReleaseDecoded();
        }
        return _drawingCounts[number] = Math.Min(count, MaxDrawings + 1);
    }
}
