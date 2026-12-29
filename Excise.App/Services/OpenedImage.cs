using System;
using System.IO;
using System.Threading;
using Excise.Core.Document;
using Excise.Core.Signatures;

namespace Excise.App.Services;

/// <summary>
/// An image, or another file that is not a PDF (<see cref="PageFiles"/>), opened as a document (#2380), or a
/// signed <c>.p7m</c> file with a PDF in it. The PDF made or taken out of it is a private copy in the
/// temporary folder, which is what the app then works on, so every feature that reads the open file
/// (redaction, search, signing) reads a PDF. The user's file is never written to; Save asks for a new PDF.
/// The copy is deleted when the document closes, or when the app exits.
/// </summary>
internal sealed class OpenedImage : IDisposable
{
    private readonly PrivateTempFile _copy;
    private PdfDocument? _document;

    private OpenedImage(string imagePath)
    {
        ImagePath = imagePath;
        IsSignedFile = SignedEnvelope.IsNamedLikeOne(imagePath);
        SuggestionPath = IsSignedFile ? SignedFileContent.PdfPathFor(imagePath) : Path.ChangeExtension(imagePath, ".pdf");
        _copy = new PrivateTempFile("excise-image-", Path.GetFileName(SuggestionPath));
    }

    /// <summary>The file the user opened.</summary>
    public string ImagePath { get; }

    /// <summary>It is a <c>.p7m</c> file, whose signature is around the PDF and not in it.</summary>
    public bool IsSignedFile { get; }

    /// <summary>How many electronic signatures the file holds that Excise cannot check, and that its PDF does not have.</summary>
    public int UncheckedSignatures { get; private set; }

    /// <summary>The same place and name, as a PDF. There need not be one.</summary>
    public string SuggestionPath { get; }

    /// <summary>The converted copy.</summary>
    public string PdfPath => _copy.Path;

    /// <summary>The file is opened through a copy, not directly.</summary>
    public static bool IsNeededFor(string path) => PageFiles.Opens(path) || SignedEnvelope.IsNamedLikeOne(path);

    /// <exception cref="InvalidDataException">The file is not one Excise can read, or is too large.</exception>
    /// <exception cref="SignedEnvelopeException">The signed file has no document in it that can be read.</exception>
    /// <exception cref="NotAPdfInsideException">The signed file holds something else than a PDF.</exception>
    public static OpenedImage Create(string imagePath)
    {
        var opened = new OpenedImage(Path.GetFullPath(imagePath));
        try
        {
            if (opened.IsSignedFile)
            {
                File.WriteAllBytes(opened.PdfPath, SignedFileContent.ReadPdf(imagePath));
                return opened;
            }
            if (PageFiles.KindOf(imagePath)?.Open is { } open)
            {
                opened._document = open(imagePath, opened.PdfPath);
                return opened;
            }
            using var document = PageFiles.ToDocument(imagePath)
                ?? throw new InvalidDataException(UiText.Format(Strings.IsNotAFileExciseCan, Path.GetFileName(imagePath)));
            document.Save(opened.PdfPath);
            opened.UncheckedSignatures = PageFiles.KindOf(imagePath)?.CountSignatures?.Invoke(imagePath) ?? 0;
            return opened;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The copy, when it is open already because its pages are still being written; null when it is to be opened
    /// from <see cref="PdfPath"/>. The caller owns it.
    /// </summary>
    public PdfDocument? TakeDocument() => Interlocked.Exchange(ref _document, null);

    public void Dispose()
    {
        TakeDocument()?.Dispose();
        _copy.Dispose();
    }
}
