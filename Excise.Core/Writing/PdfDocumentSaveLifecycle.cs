using Excise.Core.Document;
using Excise.Objects.Encryption;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Writing;

/// <summary>
/// Owns the document-level lifecycle that precedes each fresh serialization.
/// </summary>
/// <remarks>
/// Registered authoring policies finalize against the live document first.
/// The resulting <see cref="PdfDocumentSaveSession"/> then provides one
/// writer-facing view of the existing object store; it is not another
/// document graph or serializer.
/// </remarks>
internal sealed class PdfDocumentSaveLifecycle
{
    private readonly PdfDocumentObjectStore _objectStore;
    private readonly PdfDictionary _trailer;
    private readonly PdfDictionary _catalog;
    private readonly string _version;
    private readonly List<Action> _preSaveActions = [];
    private readonly List<Action> _afterWriteActions = [];

    internal PdfDocumentSaveLifecycle(
        PdfDocumentObjectStore objectStore,
        PdfDictionary trailer,
        PdfDictionary catalog,
        string version)
    {
        _objectStore = objectStore;
        _trailer = trailer;
        _catalog = catalog;
        _version = version;
    }

    internal PdfStandardSecurityHandler? SecurityHandler
        => _objectStore.SecurityHandler;

    internal void RegisterPreSaveAction(Action action, Action? afterWrite = null)
    {
        ArgumentNullException.ThrowIfNull(action);
        _preSaveActions.Add(action);
        if (afterWrite != null)
            _afterWriteActions.Add(afterWrite);
    }

    internal void EndSave()
    {
        foreach (var action in _afterWriteActions)
            action();
    }

    internal PdfReference? GetReferenceTo(PdfObject obj)
        => _objectStore.GetReferenceTo(obj);

    internal PdfDocumentSaveSession BeginSave(bool emptyLockedAttachments)
    {
        // Snapshot registrations before execution. An idempotent action may
        // register later work, but that work belongs to the next Save rather
        // than running unpredictably inside the current iteration.
        foreach (var action in _preSaveActions.ToArray())
            action();

        return new PdfDocumentSaveSession(
            _objectStore, _trailer, _catalog, _version, emptyLockedAttachments);
    }
}

/// <summary>
/// One post-finalization, writer-facing view of a document save.
/// </summary>
/// <remarks>
/// Reachability and object enumeration are evaluated lazily at the same point
/// the writer needs them, then cached so compressed-format fallback cannot
/// traverse a different graph during the same write.
/// </remarks>
internal sealed class PdfDocumentSaveSession
{
    private readonly PdfDocumentObjectStore _objectStore;
    private IReadOnlyList<(int ObjectNumber, int Generation, PdfObject Object)>? _objects;
    private HashSet<int>? _named;
    private readonly bool _emptyLockedAttachments;

    internal PdfDocumentSaveSession(
        PdfDocumentObjectStore objectStore,
        PdfDictionary trailer,
        PdfDictionary catalog,
        string version,
        bool emptyLockedAttachments)
    {
        _objectStore = objectStore;
        _emptyLockedAttachments = emptyLockedAttachments;
        Catalog = catalog;
        Version = version;
        CatalogReference = trailer.Get<PdfReference>("Root");
        InfoReference = trailer.GetReferenceOrNull("Info");
        ExistingIdArray = trailer.TryGetDirectArray("ID", out var idArray)
            ? idArray
            : null;
    }

    internal PdfDictionary Catalog { get; }

    internal string Version { get; }

    internal PdfReference CatalogReference { get; }

    internal PdfReference? InfoReference { get; }

    internal PdfArray? ExistingIdArray { get; }

    /// <summary>The first number for an object the writer adds that <see cref="UnusedNumberFrom"/> allows.</summary>
    internal int NextFreeObjectNumber => UnusedNumberFrom(_objectStore.NextFreeObjectNumber);

    /// <summary>
    /// <paramref name="number"/>, or the next one no reference names. A file may refer to an object it does not
    /// have, which means null; an object the writer adds must not take that number and become the target.
    /// </summary>
    internal int UnusedNumberFrom(int number)
    {
        _ = Objects;
        while (_named!.Contains(number))
            number = checked(number + 1);
        return number;
    }

    internal IReadOnlyList<(int ObjectNumber, int Generation, PdfObject Object)> Objects
        => _objects ??= BuildReachableObjectSnapshot();

    internal PdfObject Resolve(PdfObject obj)
        => _objectStore.Resolve(obj);

    private IReadOnlyList<(int ObjectNumber, int Generation, PdfObject Object)>
        BuildReachableObjectSnapshot()
    {
        var roots = new List<PdfObject> { CatalogReference };
        if (InfoReference != null)
            roots.Add(InfoReference);

        var reachable = _named = _objectStore.ComputeReachableObjects(roots);
        if (_objectStore.SeparateNestedStreams())
            reachable = _named = _objectStore.ComputeReachableObjects(roots);
        var objects = _objectStore.GetAllObjects()
            .Where(item => reachable.Contains(item.ObjectNumber))
            .OrderBy(item => item.ObjectNumber)
            .ToArray();
        // A save writes new encryption or none, so bytes under the old one could never be read again.
        for (var index = 0; index < objects.Length; index++)
        {
            if (objects[index].Object is not PdfStream stream || !_objectStore.IsLocked(stream))
                continue;
            if (!_emptyLockedAttachments)
                throw new PdfEncryptionNotSupportedException(
                    "The attachments in this document are encrypted. Open it with its password to save it.");
            objects[index].Object = new PdfStream(new PdfDictionary { ["Type"] = new PdfName("EmbeddedFile") }, []);
        }
        return objects;
    }
}
