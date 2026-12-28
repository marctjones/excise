using System;
using System.IO;

namespace Excise.App.Services;

/// <summary>
/// An image, or another file that is not a PDF (<see cref="PageFiles"/>), opened as a document (#2380). It is converted to a private PDF in the temporary folder,
/// which is what the app then works on, so every feature that reads the open file (redaction, search,
/// signing) reads a PDF. The file is never written to; Save asks for a new PDF. The copy is deleted
/// when the document closes, or when the app exits.
/// </summary>
internal sealed class OpenedImage : IDisposable
{
    private readonly PrivateTempFile _copy;

    private OpenedImage(string imagePath)
    {
        ImagePath = imagePath;
        _copy = new PrivateTempFile("excise-image-", Path.GetFileNameWithoutExtension(imagePath) + ".pdf");
    }

    /// <summary>The file the user opened.</summary>
    public string ImagePath { get; }

    /// <summary>The converted copy.</summary>
    public string PdfPath => _copy.Path;

    /// <exception cref="InvalidDataException">The file is not one Excise can read, or is too large.</exception>
    public static OpenedImage Create(string imagePath)
    {
        var opened = new OpenedImage(Path.GetFullPath(imagePath));
        try
        {
            using var document = PageFiles.ToDocument(imagePath)
                ?? throw new InvalidDataException($"{Path.GetFileName(imagePath)} is not a file Excise can read.");
            document.Save(opened.PdfPath);
            return opened;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    public void Dispose() => _copy.Dispose();
}
