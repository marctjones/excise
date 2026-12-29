using Excise.Core.Content;
using Excise.Core.Document;
using Excise.Core.Filters;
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
    private const int OrdinaryRatio = 20;
    private const int UnusualRatio = 200;
    private const long HugeBytes = 128L * 1024 * 1024;

    /// <summary>A drawing that repeats others more often than this is never finished.</summary>
    private const long MaxDrawings = 1_000_000;
    private const int MaxNesting = 200;
    private const int MaxDrawingBytes = 16 * 1024 * 1024;

    private static readonly string[] ElsewhereKeys = ["F", "FFilter", "FDecodeParms", "Ref"];

    /// <summary>The drawings that name others: by object number, each name and the number it stands for.</summary>
    private readonly Dictionary<int, Dictionary<string, int>> _drawings = [];
    private readonly Dictionary<int, long> _drawingCounts = [];
    private long _unusualBytes;
    private int _damaged;
    private bool _isHuge;

    /// <summary>What a cleaning empties when all of it together is too much.</summary>
    private readonly List<PdfStream> _unusualStreams = [];
    private readonly List<PdfStream> _damagedStreams = [];

    /// <summary>The drawings, by object number, that alone repeat others too often.</summary>
    private readonly List<int> _endless = [];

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

        if (_isHuge)
            findings.Add(SafetyFindingKind.HugeData, $"{HugeBytes / (1024 * 1024)}", remove: () => _unusualStreams.ForEach(s => s.DecodedData = []));
        if (_damaged > 0)
            findings.Add(SafetyFindingKind.DamagedData, count: _damaged,
                remove: () => _damagedStreams.ForEach(s => s.DecodedData = ReadablePart(s)));
        // Objects that nothing uses may well be broken, so ask only about the others.
        if (hasUnreadable && document.CountUnreadableObjects() is > 0 and var unreadable)
            findings.Add(SafetyFindingKind.UnreadableObjects, count: unreadable);
        foreach (var number in _drawings.Keys)
            CountDrawings(number, 0);
        foreach (var number in _endless)
            findings.Add(SafetyFindingKind.RepeatedDrawing, remove: () => Empty(number));
    }

    /// <summary>The stream's data, or the page that a form stands for, is in another file (7.3.8.2, 8.10.4).</summary>
    private void Elsewhere(PdfStream stream)
    {
        var name = OutsideName.OfFile(document, stream.GetOptional("F"))
            ?? OutsideName.OfFile(document, stream.ResolveDictionary(document, "Ref")?.GetOptional("F"));
        if (name != null)
            findings.Add(SafetyFindingKind.ContentFromElsewhere, name, remove: () =>
            {
                foreach (var key in ElsewhereKeys)
                    stream.Remove(key);
            });
    }

    private void Empty(int number)
    {
        if (document.ResolveUndecoded(new PdfReference(number, 0)) is PdfStream stream)
            stream.DecodedData = [];
    }

    /// <summary>What can be read of damaged data. With a predictor or several filters the start alone makes no sense.</summary>
    private static byte[] ReadablePart(PdfStream stream) =>
        stream.Filters is ["FlateDecode" or "Fl"] && !stream.ContainsKey("DecodeParms") && !stream.ContainsKey("DP")
            ? FlateFilterDecoder.DecodeUntilDamage(stream.EncodedData, MaxDrawingBytes)
            : [];

    private void Unpack(PdfStream stream)
    {
        // One is enough to know, and each more could take seconds.
        if ((_isHuge && !findings.ForCleaning) || !stream.IsFiltered)
            return;
        // The objects in it are read by now, and a new file has its own.
        var isContainer = stream.GetDirectNameOrNull("Type") is "ObjStm" or "XRef";
        var wasUnpacked = stream.IsDecoded;
        var isHuge = stream.DecodesToMoreThan(HugeBytes);
        if (!isHuge && !stream.TryEnsureDecoded())
        {
            // Unpacking is refused only past the limit for one stream, which data inside other data can reach.
            if (stream.DecodeFailureReason?.Contains("decode ceiling", StringComparison.Ordinal) == true)
                isHuge = true;
            else if (stream.EncodedData.Length > 0 && !stream.Filters.Any(IsPictureFilter))
            {
                _damaged++;
                if (!isContainer)
                    _damagedStreams.Add(stream);
            }
        }
        var unpacked = isHuge ? HugeBytes : stream.IsDecoded ? stream.DecodedData.LongLength : 0;
        // How large a huge one gets is not known, only that it passes the limit.
        if (unpacked / (isHuge ? OrdinaryRatio : UnusualRatio) > stream.EncodedData.LongLength)
        {
            _unusualBytes += unpacked;
            if (findings.ForCleaning && !isContainer)
                _unusualStreams.Add(stream);
        }
        _isHuge |= _unusualBytes >= HugeBytes;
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

    /// <summary>How many drawings are made for one of <paramref name="number"/>.</summary>
    private long CountDrawings(int number, int depth)
    {
        if (!_drawings.TryGetValue(number, out var others) || !others.Values.Any(_drawings.ContainsKey))
            return 1;
        if (_drawingCounts.TryGetValue(number, out var known))
            return known;
        if (depth > MaxNesting)
        {
            _endless.Add(number);
            return _drawingCounts[number] = 1;
        }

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
        // It counts as empty from here on, so that what draws it is judged by the rest.
        if (count > MaxDrawings)
        {
            _endless.Add(number);
            count = 1;
        }
        return _drawingCounts[number] = count;
    }
}
