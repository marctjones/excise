using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Excise.Core.Document;
using Excise.Core.Localization;
using Excise.Objects.Encryption;
using Excise.Objects.Filters;
using Excise.Objects.IO;
using Excise.Objects.Parsing;
using Excise.Objects.Primitives;

namespace Excise.Core.Writing;

/// <summary>
/// Adds to the end of a PDF and leaves every byte already in it alone (ISO 32000-2 §7.5.6), which is
/// what keeps the signatures in it valid (#2592).
/// </summary>
/// <remarks>
/// <para><b>Never for a redaction.</b> The old bytes stay in the file, so removed text would still be
/// there. It opens the file itself, and so cannot be handed a document that was edited or redacted;
/// <c>IncrementalUpdateBoundaryTests</c> keeps the redaction code away from it.</para>
/// <para><b>The caller names every existing object it changed</b> with <see cref="Include"/>. Changes
/// are not detected: a list edited inside an object leaves no trace. Objects added to
/// <see cref="Document"/> are found from the named ones.</para>
/// </remarks>
internal sealed class PdfIncrementalUpdate : IDisposable
{
    /// <summary>ISO 32000-1 Annex C: the largest object number other readers accept.</summary>
    private const int LargestObjectNumber = 8_388_607;

    /// <summary>A cross-reference table has ten digits for an offset (§7.5.4).</summary>
    private const long LargestTableOffset = 9_999_999_999;

    private static readonly string[] NotCarriedToNewTrailer =
    [
        "Size", "Prev", "XRefStm", "ID",
        // The keys a cross-reference stream's dictionary has beside the trailer's.
        "Type", "W", "Index", "Filter", "DecodeParms", "Length", "F", "FFilter", "FDecodeParms", "DL",
    ];

    private readonly Stream _source;
    private readonly long _previousSection;
    private readonly bool _previousIsStream;
    private readonly int _firstNewObject;
    private readonly SortedSet<int> _named = [];

    private PdfIncrementalUpdate(
        Stream source, PdfDocument document, long previousSection, bool previousIsStream, int firstNewObject)
    {
        _source = source;
        Document = document;
        _previousSection = previousSection;
        _previousIsStream = previousIsStream;
        _firstNewObject = firstNewObject;
    }

    /// <summary>The file as it is on disk, to make the changes in.</summary>
    internal PdfDocument Document { get; }

    /// <summary>
    /// Open a file to add to. <paramref name="source"/> is closed with this, also when opening fails.
    /// </summary>
    /// <param name="source">The file.</param>
    /// <param name="allowRestricted">Also open a file that is encrypted but opens without a password. What is added
    /// is encrypted with the file's own key.</param>
    /// <exception cref="CannotAppendException">The file cannot be added to; the message says why.</exception>
    internal static PdfIncrementalUpdate Open(Stream source, bool allowRestricted = false)
    {
        var document = PdfDocument.Open(source, new PdfOpenOptions { AllowEncrypted = true, OwnsStream = true });
        try
        {
            if (document.IsEncrypted && !(allowRestricted && document.SecurityHandler != null))
                throw new CannotAppendException(CannotAppendReason.Encrypted, Messages.TheFileIsPasswordProtected);
            if (document.WasRepairedToOpen || !StartsWithHeader(source))
                throw new CannotAppendException(CannotAppendReason.Damaged, Messages.TheFileIsDamagedAndHad);

            var (section, isStream) = LastSection(source);
            var size = Math.Max(document.Trailer.GetDirectInt("Size", 0), document.NextFreeObjectNumber);
            if (size > LargestObjectNumber - 100_000)
                throw new CannotAppendException(CannotAppendReason.Damaged, Messages.TheFileHasNoFreeObject);
            document.ReserveObjectNumbersBelow(size);
            return new PdfIncrementalUpdate(source, document, section, isStream, size);
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>Name an existing object that was changed, or a new one that nothing else named points to.</summary>
    /// <exception cref="CannotAppendException">
    /// It sits inside another object, where the format wants one of its own.
    /// </exception>
    internal void Include(PdfObject changed)
    {
        _named.Add(Document.FindObjectNumber(changed)
            ?? throw new CannotAppendException(CannotAppendReason.Damaged, Messages.TheFileStoresAPartThat));
    }

    /// <summary>Name an existing object that was changed by its number. A new one needs no name.</summary>
    internal void Include(int number)
    {
        if (number < _firstNewObject)
            _named.Add(number);
    }

    /// <summary>
    /// Write the file, unchanged, then the named objects, the new ones they lead to, a
    /// cross-reference section of the kind the file already ends with, and a trailer.
    /// </summary>
    /// <returns>The length of the unchanged part: where the additions start.</returns>
    internal long WriteTo(Stream destination)
    {
        var start = destination.Position;
        _source.Position = 0;
        _source.CopyTo(destination);
        var originalLength = destination.Position - start;
        if (!EndsWithLineBreak())
            Write(destination, "\n");

        var offsets = new SortedDictionary<int, (long Offset, int Generation)>();
        foreach (var number in ObjectsToWrite())
        {
            var generation = Document.GenerationOf(number);
            offsets[number] = (destination.Position - start, generation);
            WriteObject(destination, number, generation, Document.GetObject(number), Document.SecurityHandler);
        }

        WriteSection(destination, destination.Position - start, offsets, TrailerEntries(), (_previousSection, _previousIsStream), _firstNewObject);
        return originalLength;
    }

    /// <summary>
    /// End a file with the cross-reference section and trailer for objects just written to it, of the kind the
    /// file had already.
    /// </summary>
    /// <param name="section">Where <paramref name="destination"/> stands, counted from the start of the PDF.</param>
    /// <param name="trailer">The last trailer. Its entries about its own section are left out.</param>
    internal static void WriteSection(
        Stream destination, long section, SortedDictionary<int, (long Offset, int Generation)> offsets,
        PdfDictionary trailer, (long Offset, bool IsStream) previous, int firstNewObject)
    {
        if (previous.IsStream)
            WriteCrossReferenceStream(destination, section, offsets, trailer, previous.Offset, firstNewObject);
        else
            WriteCrossReferenceTable(destination, section, offsets, trailer, previous.Offset, firstNewObject);
        Write(destination, $"startxref\n{section}\n%%EOF\n");
    }

    public void Dispose()
    {
        Document.Dispose();
        _source.Dispose();
    }

    /// <summary>The named objects, and every new object they lead to. An old object is never followed.</summary>
    private SortedSet<int> ObjectsToWrite()
    {
        var numbers = new SortedSet<int>(_named);
        var pending = new Stack<PdfObject>(_named.Select(n => Document.GetObject(n)));
        while (pending.Count > 0)
        {
            switch (pending.Pop())
            {
                case PdfReference reference when reference.ObjectNum >= _firstNewObject && numbers.Add(reference.ObjectNum):
                    pending.Push(Document.GetObject(reference.ObjectNum));
                    break;
                case PdfDictionary dictionary:
                    foreach (var value in dictionary.Values)
                        pending.Push(value);
                    break;
                case PdfArray array:
                    foreach (var value in array)
                        pending.Push(value);
                    break;
            }
        }
        return numbers;
    }

    /// <summary>Write one object, with the encryption it needs in the file.</summary>
    /// <param name="encryption">The encryption of the file, or null for an object that stays readable.</param>
    internal static void WriteObject(
        Stream destination, int number, int generation, PdfObject obj, PdfStandardSecurityHandler? encryption = null)
    {
        Func<byte[], byte[]>? encryptString =
            encryption == null ? null : plaintext => encryption.EncryptString(number, generation, plaintext);
        Write(destination, $"{number} {generation} obj\n");
        var text = new StringBuilder();
        if (obj is PdfStream stream)
        {
            var data = stream.EncodedData;
            // The XMP metadata can be left readable, and readers rely on it (§7.6.1).
            if (encryption != null && (encryption.EncryptMetadata || stream.GetDirectNameOrNull("Type") != "Metadata"))
                data = encryption.EncryptStream(number, generation, data);
            stream["Length"] = new PdfInteger(data.Length);
            PdfObjectWriter.SerializeStreamDictionary(stream, text, encryptString);
            text.Append("\nstream\n");
            destination.Write(Encoding.Latin1.GetBytes(text.ToString()));
            destination.Write(data);
            Write(destination, "\nendstream");
        }
        else
        {
            PdfObjectWriter.SerializeObject(obj, text, encryptString);
            destination.Write(Encoding.Latin1.GetBytes(text.ToString()));
        }
        Write(destination, "\nendobj\n");
    }

    private static void WriteCrossReferenceTable(
        Stream destination, long section, SortedDictionary<int, (long Offset, int Generation)> offsets,
        PdfDictionary trailer, long previous, int firstNewObject)
    {
        if (section > LargestTableOffset)
            throw new CannotAppendException(CannotAppendReason.TooLarge, Messages.TheFileIsTooLargeFor);

        var table = new StringBuilder("xref\n0 1\n0000000000 65535 f \n");
        foreach (var (first, count) in Runs(offsets.Keys))
        {
            table.Append(CultureInfo.InvariantCulture, $"{first} {count}\n");
            for (var number = first; number < first + count; number++)
                table.Append(CultureInfo.InvariantCulture, $"{offsets[number].Offset:D10} {offsets[number].Generation:D5} n \n");
        }
        table.Append("trailer\n");
        PdfObjectWriter.SerializeObject(NewTrailer(trailer, previous, Math.Max(firstNewObject, offsets.Keys.LastOrDefault() + 1)), table);
        table.Append('\n');
        destination.Write(Encoding.Latin1.GetBytes(table.ToString()));
    }

    private static void WriteCrossReferenceStream(
        Stream destination, long section, SortedDictionary<int, (long Offset, int Generation)> offsets,
        PdfDictionary trailer, long previous, int firstNewObject)
    {
        // The section lists itself (§7.5.8.1).
        var own = Math.Max(firstNewObject, offsets.Keys.LastOrDefault() + 1);
        offsets[own] = (section, 0);

        var offsetWidth = PdfDocumentWriter.BytesNeeded(section);
        const int generationWidth = 2;
        using var rows = new MemoryStream();
        PdfDocumentWriter.WriteXRefRow(rows, 0, 0, 65535, offsetWidth, generationWidth);
        var index = new PdfArray(new PdfInteger(0), new PdfInteger(1));
        foreach (var (first, count) in Runs(offsets.Keys))
        {
            index.Add((PdfObject)new PdfInteger(first));
            index.Add((PdfObject)new PdfInteger(count));
            for (var number = first; number < first + count; number++)
                PdfDocumentWriter.WriteXRefRow(rows, 1, offsets[number].Offset, offsets[number].Generation, offsetWidth, generationWidth);
        }

        var dictionary = NewTrailer(trailer, previous, own + 1);
        dictionary["Type"] = new PdfName("XRef");
        dictionary["Index"] = index;
        dictionary["W"] = new PdfArray(new PdfInteger(1), new PdfInteger(offsetWidth), new PdfInteger(generationWidth));
        dictionary["Filter"] = new PdfName("FlateDecode");
        WriteObject(destination, own, 0, new PdfStream(dictionary, BasicStreamFilters.EncodeFlate(rows.ToArray())));
    }

    /// <summary>The last trailer, with its identifier read from wherever the file keeps it.</summary>
    private PdfDictionary TrailerEntries()
    {
        var trailer = new PdfDictionary();
        foreach (var (key, value) in Document.Trailer)
            trailer[key] = value;
        if (Document.Trailer.ResolveArray(Document, "ID") is { Count: > 0 } id
            && Document.Resolve(id[0]) is PdfString original)
            trailer["ID"] = new PdfArray(original);
        else
            trailer.Remove("ID");
        return trailer;
    }

    /// <summary>§7.5.6: every entry of the last trailer, except those about its own section, then <c>/Prev</c>.</summary>
    private static PdfDictionary NewTrailer(PdfDictionary last, long previous, int size)
    {
        var trailer = new PdfDictionary();
        foreach (var (key, value) in last)
        {
            if (!NotCarriedToNewTrailer.Contains(key.Value))
                trailer[key] = value;
        }
        trailer["Size"] = new PdfInteger(size);
        trailer["Prev"] = new PdfInteger(previous);

        // §14.4: the first identifier stays, the second changes with the file.
        var changed = new PdfString(RandomNumberGenerator.GetBytes(16), isHex: true);
        var first = last.GetOptional("ID") is PdfArray { Count: > 0 } id && id[0] is PdfString original
            ? new PdfString(original.Bytes, isHex: true)
            : changed;
        trailer["ID"] = new PdfArray(first, changed);
        return trailer;
    }

    private static IEnumerable<(int First, int Count)> Runs(IEnumerable<int> ascending)
    {
        int first = 0, count = 0;
        foreach (var number in ascending)
        {
            if (count > 0 && number == first + count)
            {
                count++;
                continue;
            }
            if (count > 0)
                yield return (first, count);
            (first, count) = (number, 1);
        }
        if (count > 0)
            yield return (first, count);
    }

    internal static (long Offset, bool IsStream) LastSection(Stream source)
    {
        using var parser = new XRefParser(source);
        var offset = parser.FindStartXRef();
        source.Position = offset;
        Span<byte> buffer = stackalloc byte[32];
        var text = Encoding.Latin1.GetString(buffer[..source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false)])
            .TrimStart('\0', '\t', '\n', '\f', '\r', ' ');
        if (text.StartsWith("xref", StringComparison.Ordinal))
            return (offset, false);
        if (text.Length > 0 && char.IsAsciiDigit(text[0]))
            return (offset, true);
        throw new CannotAppendException(CannotAppendReason.Damaged, "The file's last cross-reference section could not be found.");
    }

    /// <summary>Offsets are counted from the header (§7.5.2), so bytes before it make them ambiguous.</summary>
    private static bool StartsWithHeader(Stream source)
    {
        source.Position = 0;
        Span<byte> buffer = stackalloc byte[5];
        return source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) == buffer.Length
            && buffer.SequenceEqual("%PDF-"u8);
    }

    private bool EndsWithLineBreak()
    {
        if (_source.Length == 0)
            return true;
        _source.Position = _source.Length - 1;
        return _source.ReadByte() is '\n' or '\r';
    }

    private static void Write(Stream destination, FormattableString text) =>
        destination.Write(Encoding.ASCII.GetBytes(text.ToString(CultureInfo.InvariantCulture)));

    private static void Write(Stream destination, string text) => destination.Write(Encoding.ASCII.GetBytes(text));
}

/// <summary>Why a file cannot be added to.</summary>
internal enum CannotAppendReason
{
    Damaged,
    Encrypted,
    TooLarge,
}

/// <summary>The file cannot be added to without rewriting it.</summary>
internal sealed class CannotAppendException(CannotAppendReason reason, string message) : InvalidOperationException(message)
{
    internal CannotAppendReason Reason { get; } = reason;
}
