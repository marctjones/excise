using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Document;

/// <summary>
/// Opening a PDF from a file, stream or bytes, and creating an empty one.
/// The document type keeps the public names callers already use.
/// </summary>
internal static class PdfDocumentOpening
{
    /// <summary>Open a PDF document from a file.</summary>
    internal static PdfDocument Open(string path, PdfOpenOptions? options)
        // #1955: atomic replacement needs delete sharing on Windows. Keep write
        // sharing disabled so in-place writers cannot mutate this reader's bytes.
        => OpenCore(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete), ownsStream: true, options);

    /// <summary>Open a PDF document from a stream; <see cref="PdfOpenOptions.OwnsStream"/> defaults to false.</summary>
    internal static PdfDocument Open(Stream stream, PdfOpenOptions? options)
        => OpenCore(stream, options?.OwnsStream ?? false, options);

    /// <summary>Open a PDF document from a byte array.</summary>
    internal static PdfDocument Open(byte[] data, PdfOpenOptions? options)
        => OpenCore(new MemoryStream(data, writable: false), ownsStream: true, options);

    private static PdfDocument OpenCore(Stream stream, bool ownsStream, PdfOpenOptions? options)
    {
        // Taken before parsing so it describes the bytes the document reads
        // (#1683); see OnDiskFileState.FromSource.
        var source = Excise.Objects.IO.OnDiskFileState.FromSource(stream);
        var document = PdfDocumentOpenPipeline.Open(
            stream, ownsStream, options?.AllowEncrypted ?? false, options?.UserPassword, options?.Changes);
        document.SourceFileState = source;
        return document;
    }

    /// <summary>
    /// Create a new empty in-memory PDF document. The returned document
    /// has a <c>/Catalog</c>, an empty <c>/Pages</c> tree, and no pages.
    /// Use <see cref="PdfDocument.Pages"/>.<see cref="PageCollection.AddBlank"/> to
    /// append pages.
    /// </summary>
    /// <remarks>
    /// The catalog and page-tree root are registered in the one object store
    /// over an empty stream, exactly as every authoring mutation registers its
    /// objects; the writer is the only thing that ever serializes them.
    /// </remarks>
    internal static PdfDocument CreateNew(string version)
    {
#pragma warning disable CA2000 // #2363: owned by the returned document
        var store = new PdfDocumentObjectStore(
            new MemoryStream(), ownsStream: true, new Dictionary<int, XRefEntry>());
#pragma warning restore CA2000
        var catalog = new PdfDictionary { ["Type"] = new PdfName("Catalog") };
        var catalogReference = store.AddIndirectObject(catalog);
        catalog["Pages"] = store.AddIndirectObject(new PdfDictionary
        {
            ["Type"] = new PdfName("Pages"),
            ["Kids"] = new PdfArray(),
            ["Count"] = new PdfInteger(0),
        });
        var trailer = new PdfDictionary { ["Root"] = catalogReference };
        return new PdfDocument(new PdfDocumentOpenResult(
            store, trailer, catalog, Info: null, version, Excise.Objects.Encryption.PdfPermissions.AllAllowed));
    }
}
