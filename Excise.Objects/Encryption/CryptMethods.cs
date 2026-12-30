using Excise.Objects.Primitives;

namespace Excise.Objects.Encryption;

internal enum CryptMethod
{
    /// <summary>Not encrypted.</summary>
    None,
    Rc4,
    Aes,
}

/// <summary>
/// The method for each kind of data in an encrypted document: <c>/StrF</c> and <c>/StmF</c> name entries of
/// <c>/CF</c> (ISO 32000-2 §7.6.6, Tables 20 and 25), and a stream can name its own. Before V 4 everything is
/// RC4. <c>/EFF</c>, the filter a writer gives to attachments, is not used for one that names no filter: qpdf,
/// MuPDF and PDFium read such an attachment with <c>/StmF</c> (#2742).
/// </summary>
internal sealed class CryptMethods
{
    private const string Identity = "Identity";

    private readonly PdfDictionary? _filters;
    private readonly int _version;

    private CryptMethods(PdfDictionary encryptDict, int version)
    {
        _version = version;
        // GetDirect deliberately (#1050): the /Encrypt dictionary is read to derive the key, so resolving an
        // indirect entry here could need the key that does not exist yet.
        _filters = encryptDict.GetDirectDictionaryOrNull("CF");
        if (version < 4)
        {
            Strings = Streams = CryptMethod.Rc4;
            return;
        }
        Strings = Named(encryptDict.GetDirectNameOrNull("StrF") ?? Identity);
        Streams = Named(encryptDict.GetDirectNameOrNull("StmF") ?? Identity);
    }

    public CryptMethod Strings { get; }

    public CryptMethod Streams { get; }

    public static CryptMethods Read(PdfDictionary encryptDict, int version) => new(encryptDict, version);

    /// <summary>The length of the key when the dictionary doesn't give one: AES has only 128 bits in V 4.</summary>
    public static int UsualKeyBits(PdfDictionary encryptDict, int version)
        => version == 4 && Read(encryptDict, version) is { } methods && (methods.Strings == CryptMethod.Aes || methods.Streams == CryptMethod.Aes)
            ? 128
            : 40;

    /// <summary>
    /// The method for a stream: that of the filter it names itself, or else <see cref="Streams"/>.
    /// </summary>
    /// <param name="cryptFilter">The name in the stream's own <c>/Crypt</c> filter, or null without one.</param>
    public CryptMethod ForStream(string? cryptFilter)
        => cryptFilter != null ? Named(cryptFilter) : Streams;

    /// <summary>The name in the stream's own <c>/Crypt</c> filter (§7.4.10), or null without one.</summary>
    public static string? CryptFilterOf(PdfStream stream)
    {
        var index = stream.Filters.ToList().IndexOf("Crypt");
        if (index < 0)
            return null;
        var parameters = stream.DecodeParams;
        return (index < parameters.Count ? parameters[index]?.GetDirectNameOrNull("Name") : null) ?? Identity;
    }

    /// <summary>The method of the crypt filter <paramref name="name"/>.</summary>
    public CryptMethod Named(string name)
    {
        if (name == Identity)
            return CryptMethod.None;
        // V 5 has only AES-256. In V 4 a name that /CF does not define has always been read as RC4.
        var usual = _version == 5 ? CryptMethod.Aes : CryptMethod.Rc4;
        if (_filters?.GetDirectDictionaryOrNull(name) is not { } filter)
            return usual;
        return (filter.GetDirectNameOrNull("CFM") ?? "None") switch
        {
            "None" => CryptMethod.None,
            "AESV2" or "AESV3" => CryptMethod.Aes,
            _ => usual,
        };
    }
}
