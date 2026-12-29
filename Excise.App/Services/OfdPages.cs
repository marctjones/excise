using System.Collections.Generic;
using System.Threading;
using Excise.Core.Document;
using Excise.Formats.Ofd;
using Excise.Formats.Xps;
using Excise.Formats.Shared;
using Excise.Formats.Pictures;

namespace Excise.App.Services;

/// <summary>OFD documents (GB/T 33190, China's own page format) as PDF pages, with their pictures read like any other picture file.</summary>
internal static class OfdPages
{
    public static IReadOnlyList<string> Extensions { get; } = [".ofd"];

    /// <exception cref="System.IO.InvalidDataException">The file is not an OFD document Excise can read, or is encrypted or too large.</exception>
    public static PdfDocument ToDocument(string path, CancellationToken cancellation) =>
        OfdConverter.ToDocument(path, static (bytes, name) => new PackagePicture(ImagePages.ReadFirst(bytes, name).Item1, null), cancellation);
}
