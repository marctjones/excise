using Excise.Core.Document;
using Excise.Forms;

namespace Excise.Xfa;

/// <summary>What the XFA code keeps for an open document, in <see cref="PdfDocument.XfaState"/>.</summary>
internal sealed class XfaDocumentState
{
    internal volatile XfaMultilineFieldNames.Memo? MultilineNames;
    internal volatile XfaPacketsMemo? Packets;
    internal XfaStaticDataSync? StaticDataSync;
    internal XfaFillSession? FillSession;
    internal XfaFallbackEmbedding? FallbackEmbedding;
    internal string? FillRefusal;
}

/// <summary>Reads and writes a document's <see cref="XfaDocumentState"/> as if they were properties of the document.</summary>
internal static class XfaDocumentProperties
{
    extension(PdfDocument document)
    {
        /// <summary>The multi-line field names, kept with the packets they were read from (#1626, <see cref="XfaMultilineFieldNames.Read"/>).</summary>
        internal XfaMultilineFieldNames.Memo? XfaMultilineNamesMemo
        {
            get => Existing(document)?.MultilineNames;
            set => Of(document).MultilineNames = value;
        }

        /// <summary>The packets last read, so that filling a form does not read its unchanged template again (#2629).</summary>
        internal XfaPacketsMemo? XfaPacketsMemo
        {
            get => Existing(document)?.Packets;
            set => Of(document).Packets = value;
        }

        /// <summary>
        /// The parsed XFA datasets and merged form of a static XFA form, kept between calls of
        /// <see cref="PdfFieldFilling.SetValue"/> so that filling many fields parses the template once (#2013). Null
        /// until the first field value is set.
        /// </summary>
        internal XfaStaticDataSync? XfaStaticDataSync
        {
            get => Existing(document)?.StaticDataSync;
            set => Of(document).StaticDataSync = value;
        }

        /// <summary>
        /// The field map and layout options of a dynamic XFA form this document laid out, so that
        /// <see cref="PdfFieldFilling.SetValue"/> on a generated field can write the datasets and lay the form out
        /// again (#2029). Null otherwise.
        /// </summary>
        internal XfaFillSession? XfaFillSession
        {
            get => Existing(document)?.FillSession;
            set => Of(document).FillSession = value;
        }

        /// <summary>The fallback font of an XFA form's pages (#2629). Null until a layout draws with it.</summary>
        internal XfaFallbackEmbedding? XfaFallbackEmbedding
        {
            get => Existing(document)?.FallbackEmbedding;
            set => Of(document).FallbackEmbedding = value;
        }

        /// <summary>
        /// Why a dynamic XFA form excise laid out and saved could not be made fillable again when it was
        /// reopened (pages added since, an older layout engine, a layout failure); null otherwise (#2031).
        /// </summary>
        internal string? XfaFillRefusal
        {
            get => Existing(document)?.FillRefusal;
            set => Of(document).FillRefusal = value;
        }
    }

    private static XfaDocumentState? Existing(PdfDocument document) => (XfaDocumentState?)Volatile.Read(ref document.XfaState);

    private static XfaDocumentState Of(PdfDocument document)
    {
        if (Existing(document) is { } state)
            return state;
        Interlocked.CompareExchange(ref document.XfaState, new XfaDocumentState(), null);
        return Existing(document)!;
    }
}
