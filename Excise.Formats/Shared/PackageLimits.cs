namespace Excise.Formats.Shared;

/// <summary>
/// How much of a file is read and drawn before it is refused. A real document stays far below these;
/// a small crafted zip that expands without end does not.
/// </summary>
internal sealed record PackageLimits
{
    public static PackageLimits Default { get; } = new();

    /// <summary>Entries in the zip.</summary>
    public int Entries { get; init; } = 100_000;

    /// <summary>Unpacked bytes of one part.</summary>
    public long PartBytes { get; init; } = 256L << 20;

    /// <summary>Unpacked bytes of all parts together, a part read twice counted twice.</summary>
    public long TotalBytes { get; init; } = 4L << 30;

    /// <summary>Characters in one XML part.</summary>
    public long XmlCharacters { get; init; } = 128L << 20;

    /// <summary>Canvases, visual brushes and resources inside each other.</summary>
    public int Depth { get; init; } = 256;

    /// <summary>Pages in the document.</summary>
    public int Pages { get; init; } = 50_000;

    /// <summary>Elements drawn in the document. A resource used twice counts twice.</summary>
    public int Elements { get; init; } = 20_000_000;

    /// <summary>Characters of PDF page content written for the document.</summary>
    public long ContentCharacters { get; init; } = 1L << 30;
}

/// <summary>
/// The document asks for more than <see cref="PackageLimits"/> allows. It stops the whole document, where
/// other damage costs only the picture, font or page it is in.
/// </summary>
internal sealed class PackageLimitException(string message) : Exception(message);
