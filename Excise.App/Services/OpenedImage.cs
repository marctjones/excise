using System;
using System.Collections.Generic;
using System.IO;

namespace Excise.App.Services;

/// <summary>
/// An image opened as a document (#2380). It is converted to a private PDF in the temporary folder,
/// which is what the app then works on, so every feature that reads the open file (redaction, search,
/// signing) reads a PDF. The image is never written to; Save asks for a new PDF. The copy is deleted
/// when the document closes, or when the app exits.
/// </summary>
internal sealed class OpenedImage : IDisposable
{
    private static readonly HashSet<string> Folders = [];
    private readonly string _folder;

    static OpenedImage() => AppDomain.CurrentDomain.ProcessExit += (_, _) =>
    {
        lock (Folders)
        {
            foreach (var folder in Folders)
                Delete(folder);
        }
    };

    private OpenedImage(string imagePath, string folder)
    {
        ImagePath = imagePath;
        _folder = folder;
        PdfPath = Path.Combine(folder, Path.GetFileNameWithoutExtension(imagePath) + ".pdf");
    }

    /// <summary>The file the user opened.</summary>
    public string ImagePath { get; }

    /// <summary>The converted copy.</summary>
    public string PdfPath { get; }

    /// <exception cref="InvalidDataException">The file is not an image Excise can read, or is too large.</exception>
    public static OpenedImage Create(string imagePath)
    {
        // Readable by this user only, on every platform: the picture may be private.
        var folder = Directory.CreateTempSubdirectory("excise-image-").FullName;
        lock (Folders)
            Folders.Add(folder);
        var opened = new OpenedImage(Path.GetFullPath(imagePath), folder);
        try
        {
            using var document = ImagePages.ToDocument(imagePath);
            document.Save(opened.PdfPath);
            return opened;
        }
        catch
        {
            opened.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        lock (Folders)
        {
            if (Delete(_folder))
                Folders.Remove(_folder);
        }
    }

    private static bool Delete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false; // still being read; tried again when the app exits
        }
    }
}
