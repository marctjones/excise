using System.Collections.Generic;
using System.Threading;
using Excise.Core.Document;
using Excise.Formats.Xps;
using Excise.Formats.Shared;
using Excise.Formats.Pictures;

namespace Excise.App.Services;

/// <summary>XPS documents as PDF pages, with their pictures read like any other picture file.</summary>
internal static class XpsPages
{
    /// <summary>Microsoft's own format, and the Ecma standard made from it that Windows writes since version 8.</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".xps", ".oxps"];

    /// <exception cref="System.IO.InvalidDataException">The file is not an XPS document Excise can read, or is too large.</exception>
    public static PdfDocument ToDocument(string path, CancellationToken cancellation) =>
        XpsConverter.ToDocument(path, static (bytes, name) =>
        {
            // The markup places the stored pixels, so a turn in the file's EXIF does not count.
            var (image, _, dpi) = ImagePages.ReadFirst(bytes, name);
            return new PackagePicture(image, dpi);
        }, cancellation);
}
