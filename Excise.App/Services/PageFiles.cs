using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Writing;
using Excise.Formats.Ofd;
using Excise.Formats.Xps;
using Excise.Formats.Pictures;
using Excise.Formats.DjVu;

namespace Excise.App.Services;

/// <summary>
/// One kind of file that opens as PDF pages.
/// </summary>
/// <param name="Title">Its name in a heading: "Cannot Open Image".</param>
/// <param name="Noun">Its name in a sentence, with the article: "isn't an image Excise can read".</param>
/// <param name="Extensions">With the dot, in lower case.</param>
/// <param name="ToDocument">
/// The pages as a new document. A file that cannot be read throws <see cref="InvalidDataException"/>
/// with a message written for the user.
/// </param>
/// <param name="CountPages">How many pages <paramref name="ToDocument"/> makes, without making them.</param>
/// <param name="Open">
/// For a kind whose files can take long: writes the pages to a new PDF, whose path comes second, and returns it open
/// before all of them are there (<see cref="PdfFileInParts"/>). Null when the whole file is made first.
/// </param>
/// <param name="CountSignatures">
/// How many electronic signatures a file holds that Excise cannot check; null for a kind that has none.
/// </param>
internal sealed record PageFileKind(
    string CannotOpen,
    string Noun,
    IReadOnlyList<string> Extensions,
    Func<string, CancellationToken, PdfDocument> ToDocument,
    Func<string, int> CountPages,
    Func<string, string, PdfDocument>? Open = null,
    Func<string, int>? CountSignatures = null);

/// <summary>
/// The files that are not PDFs and open as PDF pages: they can be opened, inserted and combined like
/// a PDF. A new format is one more row here, and the converter it names.
/// </summary>
internal static class PageFiles
{
    private static readonly PageFileKind[] Kinds =
    [
        new(Strings.CannotOpenImage, Strings.AnImage, ImagePages.Extensions, static (path, _) => ImagePages.ToDocument(path), ImagePages.CountPages),
        new(Strings.CannotOpenDjVuFile, Strings.ADjVuFile, DjVuPages.Extensions, DjVuToDocument, DjVuPages.CountPages, DjVuPages.Open),
        new(Strings.CannotOpenXPSDocument, Strings.AnXPSDocument, XpsConverter.Extensions, static (path, stop) => XpsConverter.ToDocument(path, stop), XpsConverter.CountPages, CountSignatures: XpsConverter.CountSignatures),
        new(Strings.CannotOpenOFDDocument, Strings.AnOFDDocument, OfdConverter.Extensions, static (path, stop) => OfdConverter.ToDocument(path, stop), OfdConverter.CountPages, CountSignatures: OfdConverter.CountSignatures),
    ];

    /// <summary>Extensions offered in the file pickers beside .pdf.</summary>
    public static IEnumerable<string> Extensions => Kinds.SelectMany(kind => kind.Extensions);

    /// <summary>The kind of the file at <paramref name="path"/>, by its extension; null for a PDF or a file Excise does not open.</summary>
    public static PageFileKind? KindOf(string path)
    {
        var extension = Path.GetExtension(path);
        return Kinds.FirstOrDefault(kind => kind.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>The file opens as pages and is not a PDF.</summary>
    public static bool Opens(string path) => KindOf(path) != null;

    /// <summary>The file's pages as a new document; null for a PDF.</summary>
    /// <exception cref="InvalidDataException">The file is damaged, too large, or not what its name says.</exception>
    public static PdfDocument? ToDocument(string path, CancellationToken cancellation = default) =>
        KindOf(path)?.ToDocument(path, cancellation);

    private static PdfDocument DjVuToDocument(string path, CancellationToken cancellation)
    {
        // The document reads the PDF for as long as it is open, also after the file has lost its name.
        using var copy = new PrivateTempFile("excise-pages-", "pages.pdf");
        return DjVuPages.ToDocument(path, copy.Path, cancellation);
    }
}
