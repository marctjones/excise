namespace Excise.Objects.Primitives;

/// <summary>
/// The file that objects come from: what a color space or a reader of a dictionary needs to follow references.
/// <c>PdfDocument</c> is one.
/// </summary>
public interface IPdfObjectSource
{
    /// <summary>The file's catalog dictionary (ISO 32000-2 §7.7.2).</summary>
    PdfDictionary Catalog { get; }

    /// <summary>The object a reference points to; any other object is returned as it is.</summary>
    PdfObject Resolve(PdfObject obj);
}
