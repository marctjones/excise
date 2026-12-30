using Excise.Objects.Primitives;

namespace Excise.Core.Document;

public partial class PdfDocument
{
    private object? _redactionRecord;

    /// <summary>
    /// What redaction keeps about this document while it is open. The document does not know what is in it, and
    /// never saves it. <paramref name="create"/> makes it on first use.
    /// </summary>
    internal object RedactionRecord(Func<object> create) =>
        _redactionRecord ?? Interlocked.CompareExchange(ref _redactionRecord, create(), null) ?? _redactionRecord!;

    /// <summary>
    /// #2662: give a redacted document an identifier of its own (§14.4). The source's links the copy to the
    /// original, and a program can have put readable text in it. A save derives any encryption key from
    /// the identifier it writes, so an encrypted copy still opens.
    /// </summary>
    internal void ReplaceFileId()
    {
        var id = new PdfString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), isHex: true);
        Trailer["ID"] = new PdfArray(id, id);
    }
}
