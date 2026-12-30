using Excise.Core.Document;
using Excise.Objects;
using Excise.Objects.Localization;
using Excise.Objects.Primitives;

namespace Excise.Interchange;

/// <summary>The file cannot be read as form data. The message is written for the user.</summary>
internal sealed class FormsDataException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A form field in a data file.</summary>
/// <param name="FullName">The fully qualified name (ISO 32000-2 §12.7.4.2).</param>
/// <param name="Values">The value; several for a list with more than one choice, none for a blank field.</param>
/// <param name="IsName">The value is a check box or radio button state, which FDF writes as a name.</param>
internal sealed record FormsDataField(string FullName, IReadOnlyList<string> Values, bool IsName = false);

/// <summary>A comment in a data file: an annotation dictionary whose references are into <see cref="FormsDataFile.Objects"/>.</summary>
/// <param name="PageIndex">Zero-based.</param>
/// <param name="Dictionary">As in a PDF, except that <c>/IRT</c> is the name (<c>/NM</c>) of the comment answered.</param>
internal sealed record FormsDataAnnotation(int PageIndex, PdfDictionary Dictionary)
{
    /// <summary>Where the comment's window is (<c>/Popup</c>); null when the file does not say.</summary>
    internal PdfRectangle? Card { get; init; }
}

/// <summary>
/// Form values and comments kept apart from their PDF: what an FDF file (ISO 32000-2 §12.7.8) or an
/// XFDF file (ISO 19444-1) holds. Nothing in it is run, opened or followed.
/// </summary>
internal sealed class FormsDataFile : IDisposable
{
    internal const long MaxBytes = 64L * 1024 * 1024;
    internal const int MaxFields = 100_000;
    internal const int MaxAnnotations = 50_000;
    /// <summary>How deep fields, arrays and dictionaries may nest. The readers recurse.</summary>
    internal const int MaxDepth = 64;

    /// <summary>Holds the objects the comments refer to, such as their appearances.</summary>
    internal PdfDocument Objects { get; } = PdfDocument.CreateNew();

    /// <summary>The PDF the data belongs to, as the file writes it: a name, a path or an address.</summary>
    internal string? PdfName { get; set; }

    /// <summary>The first part of that PDF's <c>/ID</c>, which stays the same when it is edited (§14.4).</summary>
    internal byte[]? PdfId { get; set; }

    internal List<FormsDataField> Fields { get; } = [];

    internal List<FormsDataAnnotation> Annotations { get; } = [];

    /// <summary>Parts of the file that Excise does not use, in sentences for the user.</summary>
    internal List<string> Notes { get; } = [];

    /// <summary>Whether a file name is one of a data file.</summary>
    internal static bool IsDataFileName(string path) =>
        path.EndsWith(".fdf", StringComparison.OrdinalIgnoreCase) || IsXfdfName(path);

    internal static bool IsXfdfName(string path) => path.EndsWith(".xfdf", StringComparison.OrdinalIgnoreCase);

    /// <exception cref="FormsDataException">The file is neither format, damaged or too large.</exception>
    internal static FormsDataFile Load(string path)
    {
        if (new FileInfo(path).Length > MaxBytes)
            throw TooLarge();
        return Read(File.ReadAllBytes(path));
    }

    /// <inheritdoc cref="Load"/>
    internal static FormsDataFile Read(byte[] data)
    {
        if (data.LongLength > MaxBytes)
            throw TooLarge();
        var file = new FormsDataFile();
        try
        {
            // The content decides, not the name: Acrobat reads either under both names.
            if (data.AsSpan(0, Math.Min(1024, data.Length)).IndexOf("%FDF-"u8) >= 0)
                FdfFormat.Read(data, file);
            else
                XfdfFormat.Read(data, file);
            return file;
        }
        catch (Exception ex)
        {
            file.Dispose();
            if (ex is FormsDataException || !ExceptionPolicy.IsRecoverable(ex))
                throw;
            throw new FormsDataException(Messages.TheFileIsDamagedAndCannot, ex);
        }
    }

    /// <summary>Whether the data was made from this PDF; null when one of the two does not say.</summary>
    internal bool? BelongsTo(PdfDocument document) =>
        PdfId is { Length: > 0 } id && IdOf(document) is { Length: > 0 } own ? id.AsSpan().SequenceEqual(own) : null;

    internal static byte[]? IdOf(PdfDocument document) =>
        document.Trailer.ResolveArray(document, "ID") is { Count: > 0 } id
            ? (document.Resolve(id[0]) as PdfString)?.Bytes
            : null;

    internal void AddField(FormsDataField field)
    {
        if (Fields.Count >= MaxFields)
            throw new FormsDataException(Messages.TheFileHasTooManyForm);
        Fields.Add(field);
    }

    internal void AddAnnotation(FormsDataAnnotation annotation)
    {
        if (Annotations.Count >= MaxAnnotations)
            throw new FormsDataException(Messages.TheFileHasTooManyComments);
        Annotations.Add(annotation);
    }

    internal void AddNote(string note)
    {
        if (!Notes.Contains(note))
            Notes.Add(note);
    }

    private static FormsDataException TooLarge() => new(MessageText.Format(Messages.TheFileIsLargerThanMB, MaxBytes / (1024 * 1024)));

    public void Dispose() => Objects.Dispose();
}
