using Excise.Core.Writing;
using Excise.Objects;
using Excise.Objects.ColorSpaces;
using Excise.Objects.Encryption;
using Excise.Objects.Filters;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Owns the single parsed object graph and the stream/parser resources that
/// give every indirect object in a <see cref="PdfDocument"/> its identity.
/// </summary>
/// <remarks>
/// This is an ownership boundary, not another document model or parser. The
/// public <see cref="PdfDocument"/> facade delegates all object access and
/// mutation here, while <see cref="PdfParser"/> remains the sole parser.
/// </remarks>
internal sealed class PdfDocumentObjectStore : IDisposable
{
    private readonly Stream _stream;
    private bool _ownsStream;
    private readonly Dictionary<int, XRefEntry> _xref;
    private readonly Dictionary<int, PdfObject> _objectCache = new();
    /// <summary>Slots <see cref="ReplaceIndirectObject"/> wrote: never evictable (the file holds the predecessor).</summary>
    private readonly HashSet<int> _replacedObjects = new();
    /// <summary>Objects <see cref="RemoveObject"/> took out, for <see cref="CaptureChanges"/>.</summary>
    private readonly HashSet<int> _removedObjects = new();
    /// <summary>Objects whose bytes did not parse and so resolve to null (see <see cref="IsDeclaredNull"/>).</summary>
    private readonly HashSet<int> _unparseableObjects = new();
    /// <summary>Those of <see cref="_unparseableObjects"/> that are in the file, where the table says, or in a broken object stream.</summary>
    private readonly HashSet<int> _unreadableObjects = new();
    /// <summary>Objects of which only a part could be read, because their bytes are damaged.</summary>
    private readonly HashSet<int> _partlyReadObjects = new();
    private readonly PdfParser _parser;

    // Resolution seeks and reads one shared parser/lexer stream and mutates
    // one identity cache. Serialize the complete path; Monitor is reentrant
    // for indirect lengths, object streams, and JBIG2 globals. See #376.
    private readonly object _parseLock = new();
    private readonly StreamDecompressor _decompressor = new();
    private readonly Dictionary<int, ObjectStreamCacheEntry> _objectStreamCache = new();
    private readonly HashSet<int> _decodeResolutionsInFlight = new();
    private readonly HashSet<int> _lengthResolutionsInFlight = new();

    /// <summary>
    /// #2649: how many streams may wait on each other's /Length or /JBIG2Globals. Such a stream
    /// needs one level; past the limit the reference stays unresolved, as one that names itself does.
    /// </summary>
    private const int MaxNestedStreamResolutions = 16;

    private const long MinObjectStreamParseBudget = 1024 * 1024;

    private readonly DecodedStreamBudget _decodedBudget = new(Excise.Objects.Filters.StreamDecodeLimits.MaxDecompressedBytes);

    /// <summary>Decoded bytes of all object streams, which stay in memory for the objects in them.</summary>
    private long _objectStreamBytes;

    internal PdfDocumentObjectStore(
        Stream stream,
        bool ownsStream,
        Dictionary<int, XRefEntry> xref)
    {
        _stream = stream;
        _ownsStream = ownsStream;
        _xref = xref;
#pragma warning disable CA2000 // This lexer doesn't own the stream, so it has nothing to dispose.
        _parser = new PdfParser(new PdfLexer(stream, ownsStream: false));
#pragma warning restore CA2000

        // LibreOffice and other producers may write an indirect /Length.
        // PdfParser preserves/restores its lexer position around this callback.
        _parser.IndirectObjectResolver = ResolveLengthReference;
    }

    /// <summary>Whether the file is closed with the document. Not before it is open: the pipeline may start again on it.</summary>
    internal bool OwnsStream { set => _ownsStream = value; }

    /// <summary>
    /// The objects of a file that is still being written: they are not in the cross-reference table, and asking
    /// for one waits for it. Set once, before the document is handed out.
    /// </summary>
    internal PdfFileInParts? Parts { get; set; }

    /// <summary>The object's entry: from the file's table, or from the part of the file it was written with.</summary>
    private bool TryGetEntry(int objectNumber, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out XRefEntry? entry)
    {
        // The table written before the parts may list their numbers as free.
        if (Parts?.Has(objectNumber) != true)
            return _xref.TryGetValue(objectNumber, out entry);
        entry = _removedObjects.Contains(objectNumber) ? null : Parts.Find(objectNumber);
        return entry != null;
    }

    /// <summary>Every entry in use. Waits for a file that is still being written.</summary>
    private IEnumerable<(int Number, XRefEntry Entry)> EntriesInUse()
    {
        foreach (var (number, entry) in _xref)
        {
            if (entry.InUse)
                yield return (number, entry);
        }
        if (Parts == null)
            yield break;
        foreach (var number in Parts.AllNumbers())
        {
            if (TryGetEntry(number, out var entry))
                yield return (number, entry);
        }
    }

    /// <summary>Set once by the open pipeline after it reads /Encrypt, whose strings are never encrypted (ISO 32000-2 §7.6.2).</summary>
    internal PdfStandardSecurityHandler? SecurityHandler { get; set; }

    internal bool IsDecrypting => SecurityHandler != null;

    /// <summary>
    /// Set by the open pipeline when only attachments are encrypted and the password for them is missing or
    /// wrong: the document can be read, and its attachments cannot.
    /// </summary>
    internal CryptMethods? LockedMethods { get; set; }

    // Attachments can hang on a page as well as on the document, so look at every object. Such files are rare.
    internal bool HasLockedAttachments
        => LockedMethods != null && AnyLocked(EntriesInUse().Select(item => item.Number).ToArray());

    /// <summary>Whether something reachable from <paramref name="root"/> is locked.</summary>
    internal bool HasLockedStreamsUnder(PdfObject root)
        => LockedMethods != null && AnyLocked(ComputeReachableObjects([root]));

    private bool AnyLocked(IEnumerable<int> numbers)
    {
        foreach (var number in numbers)
        {
            try
            {
                if (GetObject(number) is PdfStream stream && IsLocked(stream))
                    return true;
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                // A damaged object is not an attachment that a password would open.
            }
        }
        return false;
    }

    /// <summary>Whether <paramref name="stream"/> holds encrypted bytes that no password was given for.</summary>
    internal bool IsLocked(PdfStream stream)
    {
        if (LockedMethods == null)
            return false;
        lock (_parseLock)
            return _lockedStreams.Contains(stream);
    }

    private readonly HashSet<PdfStream> _lockedStreams = new(ReferenceEqualityComparer.Instance);

    internal int NextFreeObjectNumber => Math.Max(_firstFreeObject, HighestObjectNumber + 1);

    // Kept, not looked for each time: laying a form out adds objects by the hundred (#2629).
    private int HighestObjectNumber => _highestObjectNumber ??= _xref.Count == 0 ? 0 : _xref.Keys.Max();
    private int? _highestObjectNumber;

    /// <summary>
    /// How often an object number was given to another object, or taken away (#2889). With each object's own
    /// <see cref="PdfDictionary.MutationCount"/> it tells whether something read earlier is still what is there.
    /// </summary>
    internal int ObjectTableChanges { get; private set; }

    private void SetEntry(int number, XRefEntry entry)
    {
        ObjectTableChanges++;
        _xref[number] = entry;
        if (number > _highestObjectNumber)
            _highestObjectNumber = number;
    }

    /// <summary>How many objects the cross-reference data lists, free entries included.</summary>
    internal int XRefEntryCount => _xref.Count;

    private int _firstFreeObject = 1;

    /// <summary>Give new objects numbers from <paramref name="number"/> up (#2592).</summary>
    internal void ReserveObjectNumbersBelow(int number) => _firstFreeObject = Math.Max(_firstFreeObject, number);

    /// <summary>The number of an indirect object, by identity; null for one that sits inside another.</summary>
    internal int? FindObjectNumber(PdfObject obj)
    {
        lock (_parseLock)
        {
            foreach (var (number, cached) in _objectCache)
            {
                if (ReferenceEquals(cached, obj))
                    return number;
            }
            return null;
        }
    }

    /// <summary>The generation the file gives an object: 0 for a new one and for one in an object stream (§7.5.8.3).</summary>
    internal int GenerationOf(int objectNumber) =>
        TryGetEntry(objectNumber, out var entry) && !entry.IsCompressed ? entry.Generation : 0;

    internal PdfReference AddIndirectObject(PdfObject obj)
    {
        var next = NextFreeObjectNumber;
        SetEntry(next, new XRefEntry
        {
            Offset = 0,
            Generation = 0,
            InUse = true,
        });
        _objectCache[next] = obj;
        _removedObjects.Remove(next);
        return new PdfReference(next, 0);
    }

    /// <summary>Add an object under a number the caller chose, one that this document doesn't use.</summary>
    internal void AddIndirectObject(int number, PdfObject obj)
    {
        SetEntry(number, new XRefEntry { Offset = 0, Generation = 0, InUse = true });
        _objectCache[number] = obj;
        _removedObjects.Remove(number);
    }

    /// <summary>
    /// Move the objects <paramref name="other"/> numbered from <paramref name="first"/> up to
    /// <paramref name="end"/> here, under the same numbers. This document must not have come that far.
    /// </summary>
    internal void TakeObjects(PdfDocumentObjectStore other, int first, int end)
    {
        if (NextFreeObjectNumber > first)
            throw new InvalidOperationException("the numbers are in use.");
        for (int number = first; number < end; number++)
        {
            if (other._objectCache.Remove(number, out var obj) && other._xref.Remove(number))
                AddIndirectObject(number, obj);
        }
        other._highestObjectNumber = null;
    }

    internal void ReplaceIndirectObject(int objectNumber, PdfObject obj)
    {
        ObjectTableChanges++;
        _objectCache[objectNumber] = obj;
        _replacedObjects.Add(objectNumber);
    }

    internal void RemoveObject(int objectNumber)
    {
        ObjectTableChanges++;
        if (_xref.Remove(objectNumber) || Parts?.Has(objectNumber) == true)
            _removedObjects.Add(objectNumber);
        if (objectNumber == _highestObjectNumber)
            _highestObjectNumber = null;
        _objectCache.Remove(objectNumber);
    }

    /// <summary>
    /// What differs from the file (#2664): every object added, replaced or edited, and the numbers of
    /// those removed. Only objects already read can have been edited, so nothing is read from the file,
    /// and no stream is decoded. The result shares the streams' byte arrays, which are never written to.
    /// </summary>
    internal (List<ChangedObject> Changed, int[] Removed) CaptureChanges()
    {
        lock (_parseLock)
        {
            var changed = new List<ChangedObject>();
            foreach (var (number, obj) in _objectCache)
            {
                if (!TryGetEntry(number, out var entry) || !entry.InUse || !HasChanged(number, entry, obj))
                    continue;
                changed.Add(ChangedObject.From(number, entry.IsCompressed ? 0 : entry.Generation, obj));
            }
            return (changed, _removedObjects.ToArray());
        }
    }

    private bool HasChanged(int number, XRefEntry entry, PdfObject obj)
    {
        // The file's own cross-reference and object streams are never written.
        if (obj is PdfStream stream && stream.GetDirectNameOrNull("Type") is "ObjStm" or "XRef")
            return false;
        if (_replacedObjects.Contains(number))
            return true;
        if (_unparseableObjects.Contains(number))
            return false;
        if (!entry.IsCompressed && entry.Offset <= 0)
            return true;
        return obj is PdfDictionary { IsPristineThroughout: false } or PdfArray { IsPristineThroughout: false };
    }

    /// <summary>
    /// Put captured changes over the file (#2664). They count as changed from then on, so the next
    /// capture has them again.
    /// </summary>
    internal void RestoreChanges(IReadOnlyList<ChangedObject> changed, IReadOnlyList<int> removed)
    {
        lock (_parseLock)
        {
            foreach (var number in removed)
                RemoveObject(number);

            var streams = new List<PdfStream>();
            foreach (var change in changed)
            {
                var obj = change.ToObject();
                if (!_xref.TryGetValue(change.Number, out var entry) || !entry.InUse)
                    SetEntry(change.Number, new XRefEntry { Offset = 0, Generation = change.Generation, InUse = true });
                _unparseableObjects.Remove(change.Number);
                ReplaceIndirectObject(change.Number, obj);
                if (obj is PdfStream { IsFiltered: true } stream)
                    streams.Add(stream);
            }

            // Only once every object is in: a stream can name others. Images last: they may need globals.
            foreach (var stream in streams)
                ResolveFilterReferences(stream);
            foreach (var stream in streams.OrderBy(IsDeferredDecodeImage))
            {
                if (!LockIfEncrypted(stream))
                    PrepareFilteredStream(stream);
            }
        }
    }

    /// <summary>
    /// Copy the bytes the document was opened from (#2664). In pieces, so a page being read meanwhile
    /// waits for one piece at most. False when the source cannot be read again.
    /// </summary>
    internal bool TryCopySourceTo(Stream destination)
    {
        var buffer = new byte[1 << 20];
        Parts?.WaitForAll();
        for (long position = 0; ;)
        {
            int read;
            lock (_parseLock)
            {
                if (!_stream.CanSeek || !_stream.CanRead)
                    return false;
                var saved = _stream.Position;
                try
                {
                    _stream.Position = position;
                    read = _stream.Read(buffer, 0, buffer.Length);
                }
                finally
                {
                    _stream.Position = saved;
                }
            }
            if (read == 0)
                return true;
            destination.Write(buffer, 0, read);
            position += read;
        }
    }

    /// <summary>
    /// F3 (#1207): forget a resolved object so its bytes can be collected, WITHOUT
    /// touching the xref — the next resolve re-parses it from the file exactly as
    /// the first one did (decryption, JBIG2 globals, deferred decode and the F1 hint
    /// all run again). Used by a releasing render for an image it has finished
    /// with — its encoded bytes were the whole of what remained on the managed
    /// heap at the x4 peak after F2 (dotnet-dump: 110 MB of System.Byte[], every
    /// array rooted through _objectCache) — and by the continuous viewer once it
    /// releases a page's samples.
    ///
    /// <para>Refused, returning false, unless the re-parse would give back exactly
    /// what is being forgotten. This cache is the ONLY place an edit lives before a
    /// save: <see cref="AddIndirectObject"/> and <see cref="ReplaceIndirectObject"/>
    /// write here and nowhere else, and an in-place edit mutates the cached
    /// instance. Evicting any of those re-parses the file's original at the next
    /// resolve and silently undoes the edit — measured before this guard existed:
    /// an image dictionary edited in place, rendered once with the default options
    /// and saved, came back unedited. So the object must be the instance in the
    /// slot (not a replacement's predecessor), the slot must never have been
    /// replaced, the xref entry must point into the file (an added object has no
    /// offset), and the object must still be <see cref="PdfDictionary.IsPristine"/>.
    /// Contention on the parse lock also refuses: a viewer calls this from the UI
    /// thread and must not wait behind a band render's parse.</para>
    /// </summary>
    internal bool TryEvictFromCache(PdfObject obj)
    {
        if (obj.ObjectNumber is not { } objectNumber || obj is not PdfDictionary { IsPristine: true })
            return false;
        if (!Monitor.TryEnter(_parseLock))
            return false;
        try
        {
            if (!_objectCache.TryGetValue(objectNumber, out var cached) || !ReferenceEquals(cached, obj))
                return false;
            if (_replacedObjects.Contains(objectNumber))
                return false;
            if (!TryGetEntry(objectNumber, out var entry) || !entry.InUse)
                return false;
            if (!entry.IsCompressed && entry.Offset <= 0)
                return false;
            _objectCache.Remove(objectNumber);
            return true;
        }
        finally
        {
            Monitor.Exit(_parseLock);
        }
    }

    // Objects that hold a whole stream, which should be an object of its own (§7.3.8.1).
    private readonly List<PdfObject> _objectsAroundStreams = [];

    /// <summary>
    /// Makes every stream found inside another object an object of its own, because it can only be written so.
    /// Returns whether there was one.
    /// </summary>
    internal bool SeparateNestedStreams()
    {
        if (_objectsAroundStreams.Count == 0)
            return false;

        var left = new Stack<PdfObject>(_objectsAroundStreams);
        _objectsAroundStreams.Clear();
        while (left.Count > 0)
        {
            switch (left.Pop())
            {
                case PdfDictionary dictionary:
                    foreach (var (key, value) in dictionary.ToArray())
                    {
                        if (value is PdfStream)
                            dictionary[key] = AddIndirectObject(value);
                        left.Push(value);
                    }
                    break;
                case PdfArray array:
                    for (var i = 0; i < array.Count; i++)
                    {
                        var item = array[i];
                        if (item is PdfStream)
                            array[i] = AddIndirectObject(item);
                        left.Push(item);
                    }
                    break;
            }
        }
        return true;
    }

    internal PdfReference? GetReferenceTo(PdfObject obj)
    {
        foreach (var (number, cached) in _objectCache)
        {
            if (ReferenceEquals(cached, obj))
                return new PdfReference(number, 0);
        }

        return null;
    }

    internal HashSet<int> ComputeReachableObjects(IEnumerable<PdfObject> roots)
    {
        var reachable = new HashSet<int>();
        var stack = new Stack<PdfObject>();
        foreach (var root in roots)
            stack.Push(root);

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            switch (current)
            {
                case PdfReference reference:
                    if (reachable.Add(reference.ObjectNum))
                    {
                        PdfObject target;
                        try
                        {
                            target = GetObject(reference.ObjectNum);
                        }
                        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
                        {
                            break;
                        }

                        stack.Push(target);
                    }
                    break;
                case PdfStream stream:
                    // A stream the store put in place of the reference to it (/JBIG2Globals). By identity:
                    // a new stream made from an old one's dictionary still carries the old number.
                    if (stream.ObjectNumber is { } own
                        && _objectCache.TryGetValue(own, out var cached) && ReferenceEquals(cached, stream))
                        reachable.Add(own);
                    foreach (var value in stream.Values)
                        stack.Push(value);
                    break;
                case PdfDictionary dictionary:
                    foreach (var value in dictionary.Values)
                        stack.Push(value);
                    break;
                case PdfArray array:
                    foreach (var value in array)
                        stack.Push(value);
                    break;
            }
        }

        return reachable;
    }

    /// <summary>
    /// Object numbers the assembled cross-reference table marks in use. A
    /// snapshot, so callers may resolve objects while iterating it.
    /// </summary>
    internal int[] SnapshotInUseObjectNumbers()
    {
        Parts?.WaitForAll();
        lock (_parseLock)
            return EntriesInUse().Select(item => item.Number).OrderBy(n => n).ToArray();
    }

    /// <summary>
    /// Copy of the bytes the document was opened from, or null when the source
    /// is not seekable or is larger than <paramref name="maxBytes"/>. Reads under
    /// the parse lock and restores the stream position, so concurrent object
    /// resolution is unaffected. Used only by the unredact carrier scan, which
    /// needs the raw file to reach revisions an incremental update superseded.
    /// </summary>
    internal byte[]? TryReadSourceBytes(long maxBytes)
    {
        Parts?.WaitForAll();
        lock (_parseLock)
        {
            if (!_stream.CanSeek || !_stream.CanRead || _stream.Length > maxBytes)
                return null;
            var saved = _stream.Position;
            try
            {
                var buffer = new byte[_stream.Length];
                _stream.Position = 0;
                _stream.ReadExactly(buffer);
                return buffer;
            }
            finally
            {
                _stream.Position = saved;
            }
        }
    }

    /// <summary>See <see cref="PdfLexer.ReadsLineEndsAsLineFeeds"/>; called when the document is not encrypted.</summary>
    internal void ReadLineEndsAsLineFeeds() => _parser.Lexer.ReadsLineEndsAsLineFeeds = true;

    /// <summary>
    /// #2726: how many objects <paramref name="roots"/> lead to that are in the file but could not be read.
    /// They count as null, so a save leaves them out.
    /// </summary>
    internal int CountUnreadableObjects(IEnumerable<PdfObject> roots)
    {
        var reachable = ComputeReachableObjects(roots);
        lock (_parseLock)
            return _unreadableObjects.Count(number => reachable.Contains(number) && GetObject(number) is PdfNull)
                + _partlyReadObjects.Count(number => reachable.Contains(number) && !_replacedObjects.Contains(number));
    }

    /// <summary>
    /// Finds where an object starts when the table is wrong about it. Set by the open pipeline; null when the
    /// table was made by scanning the file, which already says where each object is.
    /// </summary>
    internal Func<int, XRefEntry?>? FindObjectByScan { get; set; }

    /// <summary>
    /// The object as its bytes say. Where the table points at something else, the file is searched for the
    /// object; where its bytes are damaged, what can still be read of it is kept (it counts as an object that
    /// a save changes). Null when nothing can be read.
    /// </summary>
    private PdfIndirectObject? ReadPastDamage(ref XRefEntry entry, int objectNumber)
    {
        if (TryParseAt(entry.Offset) is { } read && read.ObjectNumber == objectNumber)
            return read;

        if (!HasHeaderAt(entry.Offset, objectNumber))
        {
            if (FindObjectByScan?.Invoke(objectNumber) is not { } found || found.Offset == entry.Offset)
                return ReadUnderDamagedNumber(entry, objectNumber);
            entry = found;
            _xref[objectNumber] = found;
            if (TryParseAt(entry.Offset) is { } moved && moved.ObjectNumber == objectNumber)
                return moved;
        }

        _parser.KeepsWhatIsReadable = true;
        try
        {
            // What is left of a number or a name is not known to be the whole of it.
            if (TryParseAt(entry.Offset) is not { Value: PdfDictionary or PdfArray } partly)
                return null;
            _partlyReadObjects.Add(objectNumber);
            return partly;
        }
        finally
        {
            _parser.KeepsWhatIsReadable = false;
        }
    }

    /// <summary>
    /// The object at the place the table gives, whose own number is damaged: the table has no object of the
    /// number that is written there, or has it somewhere else. Otherwise the table points at a neighbour, and a
    /// second copy of that would keep what a redaction removes from the first. So each place is used once.
    /// </summary>
    private PdfIndirectObject? ReadUnderDamagedNumber(XRefEntry entry, int objectNumber)
    {
        if (FindObjectByScan == null || TryParseAt(entry.Offset) is not { } read || HeaderPositionAt(entry.Offset) is not { } place)
            return null;
        if (_xref.TryGetValue(read.ObjectNumber, out var other) && other is { InUse: true, IsCompressed: false }
            && HeaderPositionAt(other.Offset) == place)
        {
            return null;
        }
        if (!_placesOfDamagedNumbers.TryAdd(place, objectNumber) && _placesOfDamagedNumbers[place] != objectNumber)
            return null;
        return new PdfIndirectObject(objectNumber, entry.Generation, read.Value);
    }

    private readonly Dictionary<long, int> _placesOfDamagedNumbers = [];

    /// <summary>Where the first token is: blanks and comments may stand before it.</summary>
    private long? HeaderPositionAt(long offset)
    {
        try
        {
            _parser.Seek(offset);
            return _parser.Lexer.NextToken().Position;
        }
        catch (PdfParseException)
        {
            return null;
        }
    }

    private PdfIndirectObject? TryParseAt(long offset)
    {
        try
        {
            _parser.Seek(offset);
            return _parser.ParseIndirectObject();
        }
        catch (PdfParseException)
        {
            return null;
        }
    }

    private bool HasHeaderAt(long offset, int objectNumber)
    {
        try
        {
            _parser.Seek(offset);
            return PdfParser.ParseInt32Token(_parser.Lexer.NextToken(), "object number") == objectNumber
                && _parser.Lexer.NextToken().Type == PdfTokenType.Integer
                && _parser.Lexer.NextToken().IsKeyword("obj");
        }
        catch (PdfParseException)
        {
            return false;
        }
    }

    internal PdfObject GetObject(PdfReference reference)
        => GetObject(reference.ObjectNum);

    /// <summary>
    /// True when the file itself says this object is <c>null</c>: it is in use,
    /// its bytes parse, and the value is the null object. A missing, free or
    /// unparseable object also resolves to null, but is not this, and reading
    /// it as "absent" is only safe for one the file declared (#1850).
    /// </summary>
    internal bool IsDeclaredNull(PdfReference reference)
    {
        lock (_parseLock)
        {
            return GetObject(reference) is PdfNull
                && TryGetEntry(reference.ObjectNum, out var entry)
                && entry is { InUse: true, IsCompressed: false }
                && !_unparseableObjects.Contains(reference.ObjectNum);
        }
    }

    /// <param name="objectNumber">The object's number.</param>
    /// <param name="decodeLater">Leave a stream not yet read undecoded until its first reader wants it.</param>
    internal PdfObject GetObject(int objectNumber, bool decodeLater = false)
    {
        // Before the lock, so that nobody who needs another object waits too.
        Parts?.WaitFor(objectNumber);
        lock (_parseLock)
        {
            if (_objectCache.TryGetValue(objectNumber, out var cached))
                return cached;

            // ISO 32000-1 7.3.10: an undefined or free indirect reference is
            // the null object, not a document-level parse failure (#884).
            if (!TryGetEntry(objectNumber, out var entry) || !entry.InUse)
            {
                if (Parts?.IsLost(objectNumber) == true)
                {
                    _unparseableObjects.Add(objectNumber);
                    _unreadableObjects.Add(objectNumber);
                    _objectCache[objectNumber] = PdfNull.Instance;
                }
                return PdfNull.Instance;
            }

            PdfObject obj;
            if (entry.IsCompressed)
            {
                try
                {
                    obj = GetObjectFromStream(entry.ObjectStreamNumber!.Value, objectNumber);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex) && !IsNotDamage(ex))
                {
                    // #2746: undefined, as an object whose own bytes do not parse, and told to the person on saving.
                    _unparseableObjects.Add(objectNumber);
                    _unreadableObjects.Add(objectNumber);
                    _objectCache[objectNumber] = PdfNull.Instance;
                    return PdfNull.Instance;
                }
            }
            else
            {
                PdfIndirectObject indirectObject;
                if (ReadPastDamage(ref entry, objectNumber) is { } read)
                {
                    indirectObject = read;
                }
                else
                {
                    _unparseableObjects.Add(objectNumber);
                    if (HasHeaderAt(entry.Offset, objectNumber))
                        _unreadableObjects.Add(objectNumber);
                    _objectCache[objectNumber] = PdfNull.Instance;
                    return PdfNull.Instance;
                }

                // The table points at some other object: this one is undefined (§7.3.10),
                // not a second copy of its neighbour. A copy survives a save that a
                // redaction cleaned the original for (pdfjs/issue20516.pdf, whose
                // table gives unused numbers offset 0).
                if (indirectObject.ObjectNumber != objectNumber)
                {
                    _unparseableObjects.Add(objectNumber);
                    _objectCache[objectNumber] = PdfNull.Instance;
                    return PdfNull.Instance;
                }

                obj = indirectObject.Value;
                var isEncrypted = SecurityHandler != null && !IsExemptFromEncryption(obj);
                // Strings first: a filter's parameters that are an object of their own are already decrypted.
                if (isEncrypted)
                    DecryptStringsInPlace(obj, indirectObject.ObjectNumber, indirectObject.Generation);

                // Before the stream is decrypted: its /Filter may name how (/Crypt, §7.4.10).
                if (obj is PdfStream { IsFiltered: true } withFilter)
                    ResolveFilterReferences(withFilter);

                if (isEncrypted && obj is PdfStream stream)
                {
                    var cryptFilter = TakeCryptFilter(stream);
                    stream.SetEncodedData(SecurityHandler!.DecryptStream(
                        indirectObject.ObjectNumber,
                        indirectObject.Generation,
                        stream,
                        cryptFilter));
                }

                if (obj is PdfStream { IsFiltered: true } filteredStream && !LockIfEncrypted(filteredStream))
                    PrepareFilteredStream(filteredStream, decodeLater);

                // An encrypted one has no object number to make its key from.
                var nestedStreams = _parser.TakeNestedStreams();
                if (nestedStreams.Count > 0 && !isEncrypted && LockedMethods == null)
                {
                    foreach (var nested in nestedStreams.Where(s => s.IsFiltered))
                        PrepareFilteredStream(nested, decodeLater);
                    _objectsAroundStreams.Add(obj);
                }
            }

            // What the file says, byte for byte — the one state F3 may forget.
            if (SecurityHandler != null)
                PdfDictionary.MarkPristineThroughout(obj);
            else if (obj is PdfDictionary parsed)
                parsed.MarkPristine();
            _objectCache[objectNumber] = obj;
            return obj;
        }
    }

    /// <summary>The document is closed, its file cannot be read just now, or it asks for too much: that says nothing about the object.</summary>
    private static bool IsNotDamage(Exception ex) =>
        ex is ObjectDisposedException or PdfParseException { IsResourceGuard: true } or (IOException and not EndOfStreamException);

    /// <summary>Whether no password was given for <paramref name="stream"/>, which is then recorded as locked.</summary>
    private bool LockIfEncrypted(PdfStream stream)
    {
        if (LockedMethods == null || LockedMethods.ForStream(CryptMethods.CryptFilterOf(stream)) == CryptMethod.None)
            return false;
        stream.SetDecodeFailureReason("It is encrypted, and the document was opened without its password.");
        _lockedStreams.Add(stream);
        return true;
    }

    /// <summary>
    /// Resolve the JBIG2 globals of a stream whose filters are resolved, then decode it, or leave that to
    /// its first reader.
    /// </summary>
    private void PrepareFilteredStream(PdfStream filteredStream, bool decodeLater = false)
    {
        ResolveJbig2GlobalsReferences(filteredStream);

        // #1468: an image XObject's samples are decoded when someone
        // reads them, not when the object is resolved. Resolving is
        // what every /Do does just to read /Subtype — text extraction
        // rejects images that way — so eager decoding here inflated
        // every Flate image in a document on open and pinned the bytes
        // in _objectCache until close. Everything else (content
        // streams, fonts, ICC, object streams, JBIG2 globals) stays
        // eager: decryption and globals resolution above have already
        // run, so the deferred decode sees exactly the bytes and
        // DecodeParms the eager one would have.
        if (IsDeferredDecodeImage(filteredStream))
        {
            // F1 (#1207): computed HERE, under _parseLock at resolve time,
            // because resolving /ColorSpace (an ICC stream's /N, a DeviceN
            // names array) is allowed here and forbidden inside the deferred
            // decode, whose lock rule is stream lock only.
            filteredStream.ExpectedDecodedLength = EstimateDecodedImageLength(filteredStream);
            filteredStream.DeferDecode(DecodeDeferredStream);
        }
        else
        {
            // A file can have any number of object streams (#2743). Past the limit one more is
            // still read, so the total stays under twice the limit.
            var isObjectStream = filteredStream.GetDirectNameOrNull("Type") == "ObjStm";
            if (decodeLater && !isObjectStream)
            {
                filteredStream.DeferDecode(DecodeDeferredStream, verifyRedecode: true);
                return;
            }

            if (isObjectStream)
                Excise.Objects.Filters.StreamDecodeLimits.ThrowIfExceeded(_objectStreamBytes, Excise.Objects.Filters.StreamDecodeLimits.MaxDecompressedBytes);

            DecodeStream(filteredStream);

            // #1613: still decoded now, exactly as before, but a page
            // walk that has finished with the bytes may drop them
            // (PdfPage.ReleaseDecodedContentStreams) and the next
            // read re-runs this same decode on the same encoded bytes,
            // verified against a hash of what was dropped. Not object
            // streams: GetObjectFromStream decompresses those itself
            // when they read as undecoded, outside the stream's lock.
            if (isObjectStream)
            {
                _objectStreamBytes += filteredStream.IsDecoded ? filteredStream.DecodedData.LongLength : 0;
            }
            else if (filteredStream.IsDecoded)
            {
                var bytes = filteredStream.DecodedData.LongLength;
                filteredStream.MarkReleasable(DecodeDeferredStream);
                _decodedBudget.Add(filteredStream, bytes);
            }
        }
    }

    /// <summary>
    /// Which filtered streams resolve with their decode deferred (#1468): image
    /// XObjects (§8.9.5 — <c>/Subtype /Image</c>, <c>/Type</c> absent or
    /// <c>/XObject</c>). Deliberately narrow. Object streams, content streams,
    /// fonts, ICC profiles and JBIG2 globals have callers that branch on
    /// <see cref="PdfStream.IsDecoded"/> and stay decoded at resolve time
    /// (all but object streams are then marked releasable, #1613, but nothing
    /// releases them except a page walk, for its own <c>/Contents</c>).
    /// </summary>
    /// <summary>
    /// The byte count a single-stage /FlateDecode image is expected to inflate
    /// to, from its dictionary alone — or 0 when anything needed is missing,
    /// unknown, or does not fit an array. Only Flate: it is the one filter whose
    /// output size the dictionary predicts and whose decoder grows-and-copies.
    /// With a PNG predictor the inflated rows carry one filter-type byte each and
    /// are sized by the /DecodeParms the predictor itself will read.
    /// </summary>
    private long EstimateDecodedImageLength(PdfStream stream)
    {
        var filters = stream.Filters;
        if (filters.Count != 1 || filters[0] is not ("FlateDecode" or "Fl"))
            return 0;

        int width = stream.GetDirectInt("Width", 0), height = stream.GetDirectInt("Height", 0);
        if (width <= 0 || height <= 0)
            return 0;

        int bitsPerComponent, components;
        if (stream.GetDirectBool("ImageMask"))
        {
            bitsPerComponent = 1;
            components = 1;
        }
        else
        {
            bitsPerComponent = stream.GetDirectInt("BitsPerComponent", 0);
            components = ImageComponentCount(stream.GetOptional("ColorSpace"));
            if (bitsPerComponent <= 0 || components <= 0)
                return 0;
        }

        var parms = stream.DecodeParams.Count > 0 ? stream.DecodeParams[0] : null;
        long rowBytes;
        if (parms != null && parms.GetDirectInt("Predictor", 1) >= 10)
        {
            long colors = parms.GetDirectInt("Colors", 1), columns = parms.GetDirectInt("Columns", 1), bpc = parms.GetDirectInt("BitsPerComponent", 8);
            rowBytes = 1 + (colors * columns * bpc + 7) / 8;
        }
        else
        {
            rowBytes = ((long)components * bitsPerComponent * width + 7) / 8;
        }

        var expected = rowBytes * height;
        return expected > int.MaxValue ? 0 : expected;
    }

    /// <summary>Component count of an image /ColorSpace, or 0 when it cannot be read from the dictionaries.</summary>
    private int ImageComponentCount(PdfObject? colorSpace)
    {
        if (colorSpace == null)
            return 0;
        var resolved = Resolve(colorSpace);
        switch (resolved)
        {
            case PdfName name:
                {
                    var cs = Excise.Objects.ColorSpaces.PdfColorSpace.FromName(name.Value);
                    return cs.Type is Excise.Objects.ColorSpaces.PdfColorSpaceType.Unknown or Excise.Objects.ColorSpaces.PdfColorSpaceType.Pattern ? 0 : cs.Components;
                }
            case PdfArray array when array.Count >= 1 && array[0] is PdfName family:
                switch (family.Value)
                {
                    case "ICCBased":
                        return array.Count >= 2 && Resolve(array[1]) is PdfStream icc ? Math.Max(0, icc.GetDirectInt("N", 0)) : 0;
                    case "Indexed" or "I" or "Separation" or "CalGray" or "DeviceGray" or "G":
                        return 1;
                    case "CalRGB" or "Lab" or "DeviceRGB" or "RGB":
                        return 3;
                    case "DeviceCMYK" or "CMYK":
                        return 4;
                    case "DeviceN":
                        return array.Count >= 2 && Resolve(array[1]) is PdfArray names ? names.Count : 0;
                    default:
                        return 0;
                }
            default:
                return 0;
        }
    }

    private static bool IsDeferredDecodeImage(PdfStream stream)
    {
        if (stream.GetDirectNameOrNull("Subtype") != "Image")
            return false;

        var type = stream.GetDirectNameOrNull("Type");
        return type is null or "XObject";
    }

    /// <summary>
    /// Runs a stream's /Filter pipeline once, swallowing a refusal exactly as
    /// resolve-time decoding always has: one unreadable image must not fail the
    /// document open, and a decoder that ATTEMPTED the decode and refused has
    /// something worth saying, which is recorded on the stream (#1396).
    /// </summary>
    private void DecodeStream(PdfStream stream, long maxBytes = Excise.Objects.Filters.StreamDecodeLimits.MaxDecompressedBytes)
    {
        try
        {
            _decompressor.Decompress(stream, maxBytes);
        }
        // Over what this reader has room for says nothing about the stream: it is told, and nothing is recorded.
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)
            && !(maxBytes < Excise.Objects.Filters.StreamDecodeLimits.MaxDecompressedBytes && Excise.Objects.Filters.StreamDecodeLimits.IsResourceGuard(ex)))
        {
            // Image and unsupported content filters may remain encoded.
            // A decode-ceiling refusal (#1408, #2104) records its reason too:
            // without one the stream reads as "not decoded yet", and a page
            // whose content was refused looked no different from one nobody
            // had got to.
            if (ex is Excise.Objects.Filters.PdfFilterDecodeException || Excise.Objects.Filters.StreamDecodeLimits.IsResourceGuard(ex))
                stream.SetDecodeFailureReason(ex.Message);
        }
    }

    /// <summary>
    /// The deferred decode installed on image XObjects (#1468) and re-run for released streams (#1613). Runs on
    /// whichever thread first reads <see cref="PdfStream.DecodedData"/>, under
    /// that stream's own lock.
    /// </summary>
    /// <remarks>
    /// ⚠️ LOCK RULE — what keeps this deadlock-free: this method must never take
    /// <c>_parseLock</c> (no <see cref="GetObject(int)"/>, no <see cref="Resolve"/>)
    /// and must never read another stream's <see cref="PdfStream.DecodedData"/>
    /// or call its <see cref="PdfStream.TryEnsureDecoded"/>. Everything the
    /// decode needs was settled at resolve time: decryption has already
    /// replaced the encoded bytes, and <see cref="ResolveJbig2GlobalsReferences"/>
    /// has already swapped in (and decoded) the globals stream. The only lock
    /// order in the store is therefore <c>_parseLock</c> → stream lock, never
    /// the reverse. <see cref="_decompressor"/> is shared without a lock: the
    /// filter registry and its decoders hold no per-decode mutable state.
    /// </remarks>
    private void DecodeDeferredStream(PdfStream stream, long maxBytes)
    {
        DecodeStream(stream, maxBytes);
        if (stream.IsDecoded && !IsDeferredDecodeImage(stream))
            _decodedBudget.Add(stream, stream.DecodedData.LongLength);
    }

    /// <summary>
    /// Follows a chain of indirect references to the value it names. A chain
    /// that returns to an object it already passed (<c>4 0 obj 4 0 R endobj</c>,
    /// or 4 → 5 → 4) names no value. It resolves to null, by analogy with an
    /// undefined reference (ISO 32000-2 §7.3.10, which does not mention
    /// cycles). MuPDF also stops such a chain ("too many indirections") and
    /// draws the page with no content. It used to loop forever, unreachable by
    /// cancellation (#2140). Chains without a cycle are followed to any length:
    /// the spec sets no limit.
    /// </summary>
    /// <param name="obj">A value, or a reference to one.</param>
    /// <param name="decodeLater">As for <see cref="GetObject(int, bool)"/>.</param>
    internal PdfObject Resolve(PdfObject obj, bool decodeLater = false)
    {
        if (obj is not PdfReference first)
            return obj;

        obj = GetObject(first.ObjectNum, decodeLater);
        if (obj is not PdfReference)
            return obj;

        // Two or more hops are rare; only they pay for the visited set.
        var visited = new HashSet<int> { first.ObjectNum };
        while (obj is PdfReference reference)
        {
            if (!visited.Add(reference.ObjectNum))
                return PdfNull.Instance;
            obj = GetObject(reference.ObjectNum, decodeLater);
        }

        return obj;
    }

    internal IEnumerable<(int ObjectNumber, int Generation, PdfObject Object)> GetAllObjects(bool decodeLater = false)
    {
        foreach (var (objectNumber, entry) in EntriesInUse())
            yield return (objectNumber, entry.Generation, GetObject(objectNumber, decodeLater));
    }

    /// <summary>
    /// #2265: give a cross-reference table rebuilt from an object scan the
    /// objects that live only inside object streams. A scan sees object headers
    /// in the file body, and a page or catalog compressed into an
    /// <c>/ObjStm</c> has none.
    /// </summary>
    /// <remarks>
    /// <para><paramref name="containersInFileOrder"/> lists the scanned object
    /// streams by file offset. The last definition in the file wins, as in the
    /// scan itself: a later container replaces an earlier container's claim,
    /// and a plain object header later than the container keeps its slot. An
    /// incremental update that rewrites a page into a new object stream thus
    /// supersedes the original's copy.</para>
    /// <para>Runs after the security handler is set, so an encrypted file's
    /// containers decrypt like any other stream. A container that cannot be
    /// read is reported, never skipped silently.</para>
    /// </remarks>
    internal IReadOnlyList<string> AdoptRecoveredObjectStreams(IReadOnlyList<int> containersInFileOrder)
    {
        var warnings = new List<string>();
        var containers = new HashSet<int>(containersInFileOrder);
        lock (_parseLock)
        {
            foreach (var streamNumber in containersInFileOrder)
            {
                if (!_xref.TryGetValue(streamNumber, out var containerEntry) || containerEntry.IsCompressed)
                    continue;

                ObjectStreamCacheEntry index;
                try
                {
                    if (GetObject(streamNumber) is not PdfStream stream || stream.GetDirectNameOrNull("Type") != "ObjStm")
                        continue;
                    index = GetObjectStreamIndex(streamNumber, stream);
                }
                catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex)
                                           && ex is not PdfParseException { IsResourceGuard: true })
                {
                    warnings.Add(
                        $"Object stream {streamNumber} could not be read while rebuilding the cross-reference " +
                        $"table ({ex.Message}); the objects stored in it are missing.");
                    continue;
                }

                for (var slot = 0; slot < index.Offsets.Length; slot++)
                {
                    var member = index.Offsets[slot].ObjNum;
                    if (member <= 0 || containers.Contains(member))
                        continue;
                    if (_xref.TryGetValue(member, out var current)
                        && !current.IsCompressed
                        && current.Offset > containerEntry.Offset)
                    {
                        continue;
                    }
                    if (current is { InUse: true, IsCompressed: false } && !CanReadMember(streamNumber, member))
                    {
                        // Often the damage is in the number, and the object of that number is another one.
                        warnings.Add(
                            $"Object {member} in object stream {streamNumber} is damaged; the object {member} " +
                            "outside the stream is used.");
                        continue;
                    }

                    SetEntry(member, new XRefEntry
                    {
                        InUse = true,
                        ObjectStreamNumber = streamNumber,
                        IndexInStream = slot,
                    });
                    _objectCache.Remove(member);
                    _unparseableObjects.Remove(member);
                }
            }
        }

        return warnings;
    }

    private bool CanReadMember(int streamNumber, int objectNumber)
    {
        try
        {
            GetObjectFromStream(streamNumber, objectNumber);
            return true;
        }
        catch (PdfParseException ex) when (!ex.IsResourceGuard)
        {
            return false;
        }
    }

    private PdfObject GetObjectFromStream(int streamNumber, int objectNumber)
    {
        // An object stream is never stored in an object stream (§7.5.7). A damaged table can say
        // it is, even in itself, and following that has no end.
        var isCompressedItself = _xref.TryGetValue(streamNumber, out var own) && own.IsCompressed;
        var stream = (isCompressedItself ? null : GetObject(streamNumber)) as PdfStream
            ?? throw new PdfParseException($"Object stream {streamNumber} not found");

        var cached = GetObjectStreamIndex(streamNumber, stream);

        // Resolve from the /ObjStm index's object numbers, not the type-2
        // xref entry's possibly wrapped position (#869).
        if (!cached.SlotByObjectNumber.TryGetValue(objectNumber, out var slot))
            return PdfNull.Instance;

        var obj = cached.Objects[slot];
        if (obj != null)
            return obj;

        // Parsed on first request (#1670). The lexer keeps no state across a Seek, so a slot parsed alone is
        // the object the whole-stream loop used to parse for it. A slot that fails to parse throws here, and
        // GetObject reads the object as null.
        // #2651: the objects of a stream do not overlap, so together they are about as long as its data.
        // A damaged index can point many entries at the same long stretch.
        if (cached.ParsedBytes > 4L * cached.Data.Length + MinObjectStreamParseBudget)
            throw new PdfParseException($"Object stream {streamNumber} has too many overlapping objects");
        cached.Parser.Seek(cached.First + cached.Offsets[slot].Offset);
        var start = cached.Parser.Lexer.Position;
        try { obj = cached.Parser.ParseObject(); }
        catch (PdfParseException ex) when (!cached.IsCutShort)
        {
            obj = ReadMemberPastDamage(cached, start)
                ?? throw new PdfParseException($"Object {objectNumber} in object stream {streamNumber} is damaged", ex);
            _partlyReadObjects.Add(objectNumber);
        }
        finally { cached.ParsedBytes += Math.Max(0, cached.Parser.Lexer.Position - start); }
        if (cached.IsCutShort && cached.Parser.Lexer.Position >= cached.Data.Length)
            throw new PdfParseException($"Object {objectNumber} in object stream {streamNumber} is cut off");
        cached.Objects[slot] = obj;
        return obj;
    }

    private static PdfObject? ReadMemberPastDamage(ObjectStreamCacheEntry members, long start)
    {
        members.Parser.KeepsWhatIsReadable = true;
        try
        {
            members.Parser.Seek(start);
            var read = members.Parser.ParseObject();
            return read is PdfDictionary or PdfArray ? read : null;
        }
        catch (PdfParseException)
        {
            return null;
        }
        finally
        {
            members.Parser.KeepsWhatIsReadable = false;
        }
    }

    private ObjectStreamCacheEntry GetObjectStreamIndex(int streamNumber, PdfStream stream)
    {
        byte[]? readable = null;
        if (!stream.IsDecoded)
        {
            try
            {
                _decompressor.Decompress(stream);
            }
            catch (PdfParseException ex) when (!ex.IsResourceGuard)
            {
                // The objects before the damage are whole; the ones after it count as unreadable, one by one.
                readable = stream.ReadableData;
                if (readable == null)
                    throw;
            }
        }

        var data = readable ?? stream.DecodedData;
        if (!_objectStreamCache.TryGetValue(streamNumber, out var cached)
            || !ReferenceEquals(cached.Source, stream)
            || !ReferenceEquals(cached.Data, data))
        {
            cached?.Parser.Dispose();
            cached = MaterializeObjectStream(stream, data);
            cached.IsCutShort = readable != null;
            _objectStreamCache[streamNumber] = cached;
        }

        return cached;
    }

    private static ObjectStreamCacheEntry MaterializeObjectStream(PdfStream stream, byte[] data)
    {
        if (!stream.ContainsKey("N"))
            throw new PdfParseException("Object stream is missing the required /N entry");

        // -1, which the check below refuses, for an /N that is no number.
        var count = stream.GetDirectInt("N", -1);
        var first = stream.GetDirectInt("First", 0);
        if (count < 0 || (long)count * 2 > data.Length)
        {
            throw new PdfParseException(
                $"Object stream declares /N {count}, which does not fit its {data.Length}-byte index");
        }

        // Only the index is read here. The object bodies are parsed when asked for (GetObjectFromStream):
        // a document's catalog often shares an object stream with tens of thousands of objects, and parsing
        // all of them to open the file cost 0.4-0.6 s and 418 MB on pdfjs/bug1978317.pdf (#1670).
        // The parser stays with the entry for those later parses; every use is under _parseLock.
        var parser = new PdfParser(data);
        parser.Lexer.ReadsLineEndsAsLineFeeds = true; // its strings are not encrypted, the stream was
        try
        {
            return ReadObjectStreamIndex(stream, data, parser, count, first);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            parser.Dispose();
            throw;
        }
    }

    private static ObjectStreamCacheEntry ReadObjectStreamIndex(
        PdfStream stream, byte[] data, PdfParser parser, int count, int first)
    {
        var offsets = new (int ObjNum, int Offset)[count];
        for (var index = 0; index < count; index++)
        {
            var objectNumberToken = parser.Lexer.NextToken();
            var offsetToken = parser.Lexer.NextToken();
            if (objectNumberToken.Type != PdfTokenType.Integer
                || offsetToken.Type != PdfTokenType.Integer)
            {
                if (index == 0)
                    throw new PdfParseException("Invalid object stream index");
                // The objects named before the damage are where the index says.
                count = index;
                Array.Resize(ref offsets, count);
                break;
            }

            // #2134: a bare int.Parse here let an oversized index integer escape PdfDocument.Open as a
            // raw OverflowException (found by the 100,000-iteration fuzz sweep). The guarded parse
            // turns it into a typed PdfParseException.
            offsets[index] = (
                PdfParser.ParseInt32Token(objectNumberToken, "object number in object stream index"),
                PdfParser.ParseInt32Token(offsetToken, "offset in object stream index"));
        }

        // A lost /First: the first object follows its index.
        if (count > 0 && !stream.ContainsKey("First"))
            first = (int)parser.Lexer.PeekToken().Position - offsets[0].Offset;

        var slotByObjectNumber = new Dictionary<int, int>(count);
        for (var index = 0; index < count; index++)
            slotByObjectNumber.TryAdd(offsets[index].ObjNum, index);

        return new ObjectStreamCacheEntry
        {
            Source = stream,
            Data = data,
            First = first,
            Offsets = offsets,
            Objects = new PdfObject?[count],
            SlotByObjectNumber = slotByObjectNumber,
            Parser = parser,
        };
    }

    /// <summary>
    /// /Filter, /DecodeParms and their items may be objects of their own (ISO 32000-2 §7.3.8.2). A decode must
    /// not resolve anything, so their values take the place of the references here, and so do the numbers,
    /// names and booleans it reads (#2910). Left alone, the stream
    /// would read as unfiltered and its packed bytes pass for its data.
    /// </summary>
    private void ResolveFilterReferences(PdfStream stream)
    {
        foreach (var key in new[] { "Filter", "DecodeParms" })
        {
            var value = stream.GetOptional(key);
            if (value is PdfReference reference)
                value = ResolveForDecoding(reference);
            if (value is PdfArray items && items.Any(item => item is PdfReference))
            {
                var resolved = new PdfArray(items.Select(item => item is PdfReference r ? ResolveForDecoding(r) ?? r : item));
                resolved.MarkPristine(); // not an edit (#2664)
                value = resolved;
            }
            if (value != null && !ReferenceEquals(value, stream.GetOptional(key)))
                stream[key] = value;
        }
        foreach (var key in ReadForDecoding)
            ResolveInPlace(stream, key);
        foreach (var parameters in stream.DecodeParams)
        {
            if (parameters == null)
                continue;
            var wasPristine = parameters.IsPristine;
            foreach (var key in parameters.Keys.Select(k => k.Value).ToList())
                ResolveInPlace(parameters, key);
            if (wasPristine)
                parameters.MarkPristine();
        }
    }

    /// <summary>What says how a stream is decoded, besides its filters (§8.9.5 Table 87).</summary>
    private static readonly string[] ReadForDecoding = ["Type", "Subtype", "Width", "Height", "BitsPerComponent", "ImageMask"];

    /// <summary>Puts a number, name or boolean in place of the reference to it. Other kinds stay as they are.</summary>
    private void ResolveInPlace(PdfDictionary dictionary, string key)
    {
        if (dictionary.GetOptional(key) is PdfReference reference
            && ResolveForDecoding(reference) is PdfInteger or PdfReal or PdfName or PdfBoolean)
            dictionary[key] = GetObject(reference.ObjectNum);
    }

    /// <summary>The object, or null when it cannot be read or is what is being resolved already.</summary>
    private PdfObject? ResolveForDecoding(PdfReference reference)
    {
        if (_decodeResolutionsInFlight.Count >= MaxNestedStreamResolutions
            || !_decodeResolutionsInFlight.Add(reference.ObjectNum))
            return null;
        try
        {
            return GetObject(reference.ObjectNum);
        }
        catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
        {
            // Left unresolved, for decoding to classify.
            return null;
        }
        finally
        {
            _decodeResolutionsInFlight.Remove(reference.ObjectNum);
        }
    }

    private void ResolveJbig2GlobalsReferences(PdfStream stream)
    {
        foreach (var parameters in stream.DecodeParams)
        {
            if (parameters?.GetOptional("JBIG2Globals") is PdfReference reference
                && ResolveForDecoding(reference) is PdfStream globals)
            {
                // Globals are read DURING another stream's decode, and a
                // decode must never wait on a second stream's lock (see
                // DecodeDeferredStream). So a globals stream that happens to
                // be shaped like an image is decoded now, at resolve time,
                // under _parseLock — the only lock order that exists is
                // _parseLock → stream lock (#1468).
                _decodedBudget.Keep(globals);
                globals.TryEnsureDecoded();
                var wasPristine = parameters.IsPristine;
                parameters["JBIG2Globals"] = globals;
                if (wasPristine)
                    parameters.MarkPristine();
            }
        }
    }

    private PdfObject? ResolveLengthReference(int objectNumber)
    {
        lock (_parseLock)
        {
            if (_lengthResolutionsInFlight.Count >= MaxNestedStreamResolutions
                || !_lengthResolutionsInFlight.Add(objectNumber))
                return null;

            try
            {
                return GetObject(objectNumber);
            }
            catch (Exception ex) when (ExceptionPolicy.IsRecoverable(ex))
            {
                return null;
            }
            finally
            {
                _lengthResolutionsInFlight.Remove(objectNumber);
            }
        }
    }

    private bool IsExemptFromEncryption(PdfObject obj)
    {
        if (obj is not PdfStream stream)
            return false;

        var type = stream.GetDirectNameOrNull("Type");
        return type == "XRef"
            || type == "Metadata" && SecurityHandler is { EncryptMetadata: false };
    }

    /// <summary>
    /// Takes the <c>/Crypt</c> filter (§7.4.10) out of the stream, which is about to be decrypted, and returns
    /// the name it gives. Null when the stream has none.
    /// </summary>
    private static string? TakeCryptFilter(PdfStream stream)
    {
        if (CryptMethods.CryptFilterOf(stream) is not { } name)
            return null;

        var filters = stream.Filters;
        var parameters = stream.DecodeParams;
        var keptFilters = new List<PdfObject>(filters.Count);
        var keptParameters = new List<PdfObject>(filters.Count);

        for (var index = 0; index < filters.Count; index++)
        {
            var parameter = index < parameters.Count ? parameters[index] : null;
            if (filters[index] == "Crypt")
                continue;

            keptFilters.Add(new PdfName(filters[index]));
            keptParameters.Add((PdfObject?)parameter ?? PdfNull.Instance);
        }

        if (keptFilters.Count == 0)
        {
            stream.Remove("Filter");
            stream.Remove("DecodeParms");
            return name;
        }

        stream["Filter"] = keptFilters.Count == 1
            ? keptFilters[0]
            : new PdfArray(keptFilters);

        if (stream.ContainsKey("DecodeParms"))
        {
            stream["DecodeParms"] = keptParameters.Count == 1
                ? keptParameters[0]
                : new PdfArray(keptParameters);
        }

        return name;
    }

    private void DecryptStringsInPlace(PdfObject root, int objectNumber, int generation)
    {
        if (SecurityHandler == null)
            return;

        var stack = new Stack<PdfObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            switch (node)
            {
                case PdfString text:
                    text.ReplaceBytes(SecurityHandler.DecryptString(
                        objectNumber,
                        generation,
                        text.Bytes));
                    break;
                case PdfDictionary dictionary:
                    // ISO 32000-2 §7.6.2: the /Contents of a signature dictionary is a
                    // PKCS#7 blob that is NOT encrypted (its /ByteRange covers the file
                    // bytes as written). A signature dictionary is recognised by the pair,
                    // not by /Type, which Adobe's usage-rights (UR3) signatures omit. AES-
                    // decrypting it threw "not a complete block" and made such a file
                    // (IRCC forms, most Reader-extended government forms) unsavable (#1823).
                    var isSignatureValue = dictionary.GetOptional("ByteRange") is PdfArray
                        && dictionary.GetOptional("Contents") is PdfString;
                    foreach (var (key, value) in dictionary)
                    {
                        if (isSignatureValue && key == "Contents")
                            continue;
                        stack.Push(value);
                    }
                    break;
                case PdfArray array:
                    foreach (var item in array)
                        stack.Push(item);
                    break;
            }
        }
    }

    public void Dispose()
    {
        Parts?.Dispose();
        _parser.Dispose();
        foreach (var entry in _objectStreamCache.Values)
            entry.Parser.Dispose();
        if (_ownsStream)
            _stream.Dispose();
    }

    private sealed class ObjectStreamCacheEntry
    {
        public required PdfStream Source { get; init; }
        public required byte[] Data { get; init; }
        public required int First { get; init; }
        public required (int ObjNum, int Offset)[] Offsets { get; init; }
        public required PdfObject?[] Objects { get; init; }
        public required Dictionary<int, int> SlotByObjectNumber { get; init; }
        public required PdfParser Parser { get; init; }

        /// <summary>The data ends where the stream is damaged, so an object that reaches its end is not whole.</summary>
        public bool IsCutShort { get; set; }

        /// <summary>Bytes read by all object parses so far (#2651).</summary>
        public long ParsedBytes { get; set; }
    }
}
